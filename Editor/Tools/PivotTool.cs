// PivotTool.cs — the Pivot tab: a model's pivot moved in its FBX.
//
// The tab works on an instance of an FBX model in a scene (the selection, else the model Mesh Lab
// shows). The model, its current pivot, the new one and the points it can take are drawn in Mesh
// Lab's 3D view and in the Scene view, and picked there: in BBox mode a click on a point of the
// bounds (each axis at its minimum, centre or maximum: corners, middles of edges, centres of faces,
// the centre), in Vertex mode a click on a vertex, in every mode a drag of the new pivot (snapped as
// the mode says). The new pivot is a point in the instance root's space, as the instance shows the
// meshes. Apply writes it into the FBX (PivotMove): every mesh's points move against the root, and
// the objects that show the model are moved so that nothing moves in the scene.
//
// The model's whole hierarchy is listed in the tab and drawn in both views: every node's pivot, joined
// to its parent's. A node is picked in the list, by a click on its pivot in either view, or by
// selecting its object in the Hierarchy; the new pivot is then placed in that node's space, snapped to
// its meshes and those below it. Only the root's pivot is written into the FBX so far.
//
// The target is read on an event (selection, refresh, hierarchy), never on a repaint.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool("pivot", MeshLabLibraries.Assets)]
    internal sealed class PivotTool : MeshLabTab, IUvToolWindowPreferences, IUvTool3D, IUvTool3DInput
    {
        public override string ToolName => "Pivot";
        public override string ToolId => "pivot";
        public override int ToolOrder => 42;

        internal enum Snap { Free, Bounds, Vertex }

        static readonly GUIContent[] SnapOptions =
        {
            new GUIContent("Free", "Drag the new pivot anywhere; type a position for an exact one."),
            new GUIContent("BBox", "Click one of the 27 points of the model's bounds: corners, middles of edges, centres of faces, the centre."),
            new GUIContent("Vertex", "Click a vertex of the model: the one nearest the cursor lights up."),
        };

        static readonly GUIContent[] AlongOptions =
        {
            new GUIContent("Min", "The bounds' minimum along this axis."),
            new GUIContent("Centre", "The bounds' centre along this axis."),
            new GUIContent("Max", "The bounds' maximum along this axis."),
        };

        static readonly string[] SnapHints =
        {
            "Drag the blue point in the 3D view or the Scene view.",
            "Click a yellow point of the box in the 3D view or the Scene view.",
            "Click a vertex in the 3D view or the Scene view.",
        };

        static readonly string[] AxisNames = { "X", "Y", "Z" };

        /// <summary>Vertex mode draws every vertex as a dot up to this many; above it only the one under the cursor.</summary>
        const int VertexDotsLimit = 20000;

        /// <summary>How near the cursor (in points of the Scene view) a point snaps.</summary>
        const float SnapReach = 14f;

        Snap snap = Snap.Bounds;

        // ── What the tab works on, read on an event ──
        PivotTarget target;
        string noTarget;
        bool stale = true;
        Vector3[] boundsPoints = Array.Empty<Vector3>();
        readonly List<Vector3> boundsEdges = new List<Vector3>();

        /// <summary>The node whose pivot is placed: an index of <see cref="PivotTarget.nodes"/>, 0 the root.</summary>
        int edited;
        /// <summary>The nodes' pivots and the lines to their parents', in the instance root's space.</summary>
        Vector3[] nodePivots = Array.Empty<Vector3>();
        // The nodes the picked part can go under (indices into target.nodes), and the one chosen.
        readonly List<int> parentChoices = new List<int>();
        int newParent = -1;
        // The new name typed for the picked part, and the part it was typed for (by model file and path).
        string newName, newNameFor;
        readonly List<Vector3> nodeLinks = new List<Vector3>();
        /// <summary>Folded nodes of the list, by path.</summary>
        readonly HashSet<string> folded = new HashSet<string>();
        readonly List<int> treeRows = new List<int>();
        Vector2 treeScroll;

        /// <summary>The new pivot in the picked node's space: zero is where it is now.</summary>
        Vector3 pivot;

        // ── The Scene view ──
        readonly List<Vector2> screen = new List<Vector2>();
        int hoverVertex = -1;
        int hoverBounds = -1;

        // ── Mesh Lab's 3D view ──
        int previewHover = -1;   // a bounds point (BBox) or a vertex (Vertex) under the cursor
        int previewNode = -1;    // a node's pivot under the cursor
        bool previewDragging;
        bool toolsHidden;
        bool toolsWereHidden; // Tools.hidden as it was before the tab hid it

        // ── The last write ──
        string resultLine;
        UiState resultState;

        // ── Lifecycle ──

        protected override void OnActivated()
        {
            stale = true;
            SelectionChanges(MarkStale, true);
            EditorApplication.hierarchyChanged -= MarkStale;
            EditorApplication.hierarchyChanged += MarkStale;
            SceneView.RepaintAll();
        }

        // Leaving the tab gives back the Scene view's own handles and stops watching the selection.
        protected override void OnDeactivating()
        {
            SelectionChanges(MarkStale, false);
            EditorApplication.hierarchyChanged -= MarkStale;
            ShowUnityTools();
            SaveWindowPreferences();
            SceneView.RepaintAll();
        }

        protected override void OnClosing()
        {
            SelectionChanges(MarkStale, false);
            EditorApplication.hierarchyChanged -= MarkStale;
            ShowUnityTools();
        }

        // Selection.selectionChanged is a static delegate field, not an event: set from a static method.
        static void SelectionChanges(Action handler, bool on)
        {
            Selection.selectionChanged -= handler;
            if (on) Selection.selectionChanged += handler;
        }

        public override void OnRefresh() => MarkStale();

        void MarkStale()
        {
            stale = true;
            Repaint();
            SceneView.RepaintAll();
        }

        // ── Preferences ──
        bool preferencesRestored;

        [Serializable]
        sealed class SavedSettings
        {
            public bool saved;
            public Snap snap;
        }

        void RestorePreferences()
        {
            if (preferencesRestored) return;
            preferencesRestored = true;
            var saved = LoadPreferences<SavedSettings>();
            if (saved.saved) snap = MeshLabWindowPreferences.ValidEnum(saved.snap, Snap.Bounds);
        }

        public void SaveWindowPreferences()
        {
            if (preferencesRestored) SavePreferences(new SavedSettings { saved = true, snap = snap });
        }

        // ── Reading the target ──

        void ReadTarget()
        {
            stale = false;
            hoverVertex = hoverBounds = previewHover = previewNode = -1;
            previewDragging = false;
            var selected = Selection.activeGameObject;
            if (selected == null && Context != null)
                selected = Context.LodGroup != null ? Context.LodGroup.gameObject : Context.StandaloneRoot;
            var instance = PivotMove.InstanceOf(selected, out var model, out string fbxPath, out noTarget);
            if (instance == null)
            {
                target = null;
                boundsPoints = nodePivots = Array.Empty<Vector3>();
                boundsEdges.Clear();
                nodeLinks.Clear();
                return;
            }
            // The same model again (after a write, a refresh) keeps the node and the point being placed; another starts at its root's pivot.
            bool same = target != null && target.instance == instance && target.model == model;
            string editedPath = same && edited < target.nodes.Count ? target.nodes[edited].path : "";
            target = PivotMove.Read(instance, model, fbxPath);
            ReadHierarchy();
            if (!same)
            {
                folded.Clear();
                resultLine = null;
            }
            // An object of the instance selected in the Hierarchy picks its node; otherwise the node stays.
            int picked = selected != null ? target.nodes.FindIndex(n => n.shownAt == selected.transform) : -1;
            if (picked < 0) picked = Math.Max(0, target.nodes.FindIndex(n => n.path == editedPath));
            if (!same || picked != edited) pivot = Vector3.zero;
            Edit(picked);
        }

        void ReadHierarchy()
        {
            nodePivots = new Vector3[target.nodes.Count];
            nodeLinks.Clear();
            for (int i = 0; i < target.nodes.Count; i++)
            {
                nodePivots[i] = target.nodes[i].shown.MultiplyPoint3x4(Vector3.zero);
                if (target.nodes[i].parent < 0) continue;
                nodeLinks.Add(nodePivots[target.nodes[i].parent]);
                nodeLinks.Add(nodePivots[i]);
            }
        }

        // The node whose pivot is placed from now on: its meshes and those below it are what the tab snaps to.
        void Edit(int index)
        {
            edited = Mathf.Clamp(index, 0, target.nodes.Count - 1);
            PivotMove.Shape(target, edited);
            boundsPoints = PivotMove.BoundsPoints(Bounds);
            BoxEdges(Bounds, boundsEdges);
            hoverVertex = hoverBounds = previewHover = previewNode = -1;
        }

        PivotNode Node => target.nodes[edited];

        /// <summary>From the picked node's space to the instance root's.</summary>
        Matrix4x4 Frame => Node.shown;

        /// <summary>The picked node's meshes and those below it, in its space.</summary>
        Bounds Bounds => Node.bounds;

        Vector3[] Points => Node.points;

        // A node picked in the list or in a view: the Hierarchy selects its object, which the tab reads back.
        void PickNode(int index)
        {
            if (index == edited || index < 0 || index >= target.nodes.Count) return;
            pivot = Vector3.zero;
            resultLine = null;
            Edit(index);
            var at = target.nodes[index].shownAt;
            if (at != null && Selection.activeTransform != at) Selection.activeTransform = at;
            Repaint();
            SceneView.RepaintAll();
        }

        // ── Drawing ──

        public override void OnDrawSidebar()
        {
            RestorePreferences();
            if (stale) ReadTarget();
            if (target == null || target.instance == null)
            {
                UiEmptyState.Draw("No model selected",
                    (noTarget != null ? noTarget + ". " : "") +
                    "Select an instance of an FBX model in a scene (the model itself, a prefab variant of it, or one nested in another prefab).");
                UiStatus.Message(resultState, resultLine);
                return;
            }

            UiSection.Gap();
            DrawModel();
            UiSection.Gap();
            DrawHierarchy();
            UiSection.Gap();
            DrawPivot();
            UiSection.Gap();
            if (UiActions.Primary("Apply Pivot to FBX", WriteTooltip, WriteBlockedBy()))
                Later(StartWrite);
            UiStatus.Message(resultState, resultLine);
        }

        void DrawModel()
        {
            UiSection.Draw("Model", () =>
            {
                UiStatus.Note($"'{target.instance.name}' — {System.IO.Path.GetFileName(target.fbxPath)}");
                UiStatus.Note($"{target.meshes.Count} mesh(es), {target.triangles:N0} triangles, size {PivotMove.Format(target.bounds.size)}");
                foreach (string note in target.notes) UiStatus.Line(UiState.Warning, note);
                if (target.blockedBy != null) UiStatus.Line(UiState.Error, target.blockedBy);
            }, "The model the pivot moves in: the FBX behind the selected instance. Every mesh of the file moves with it.");
        }

        // The model's nodes like the Hierarchy: a click picks the node whose pivot is placed.
        void DrawHierarchy()
        {
            UiSection.Draw("Hierarchy", () =>
            {
                treeRows.Clear();
                int hiddenBelow = int.MaxValue;
                for (int i = 0; i < target.nodes.Count; i++)
                {
                    var node = target.nodes[i];
                    if (node.depth > hiddenBelow) continue;
                    hiddenBelow = int.MaxValue;
                    treeRows.Add(i);
                    if (node.children > 0 && folded.Contains(node.path)) hiddenBelow = node.depth;
                }
                float height = Mathf.Min(treeRows.Count * UiTheme.RowHeight + UiTheme.RowGap, UiTheme.StackedListHeight);
                treeScroll = EditorGUILayout.BeginScrollView(treeScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUI.skin.scrollView, GUILayout.Height(height));
                UiList.InView(treeScroll.y, height, treeRows.Count, out int first, out int last);
                GUILayout.Space(first * UiTheme.RowHeight);
                for (int r = first; r < last; r++) DrawNodeRow(treeRows[r]);
                GUILayout.Space((treeRows.Count - last) * UiTheme.RowHeight);
                EditorGUILayout.EndScrollView();
                using (new EditorGUILayout.HorizontalScope())
                {
                    UiStatus.Swatch(PivotPalette.Node, "Node pivots", "Every node's pivot, joined to its parent's: click one to pick it.", true);
                    GUILayout.FlexibleSpace();
                }
                if (edited > 0) DrawRename();
                if (edited > 0) DrawParent();
            }, "The model's nodes. Pick one (here, in the 3D view or the Scene view, or its object in the Hierarchy) to place its pivot.");
        }

        // The picked part's name, set in the FBX: the node and the mesh named after it take the new name.
        void DrawRename()
        {
            var node = target.nodes[edited];
            string key = target.fbxPath + "|" + node.path;
            if (newNameFor != key) { newName = node.name; newNameFor = key; }
            newName = UiFields.Text("Name", "The picked part's new name in the FBX. Its mesh, where it is the part's own and named after it, takes the name too.", newName);
            if (UiActions.Button($"Rename '{node.name}' to '{newName}' in FBX", RenameTooltip, UiRole.Neutral, RenameBlockedBy()))
                Later(StartRename);
        }

        const string RenameTooltip =
            "Renames the picked part in the FBX, and its mesh where the mesh is the part's own and named after it. The meshes keep their " +
            "IDs and the scenes and prefabs that use the model are rebound to the renamed objects, so nothing loses its references. " +
            "The file cannot be undone.";

        string RenameBlockedBy()
        {
            var node = target.nodes[edited];
            if (newName == node.name) return "Type a new name";
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            string problem = FbxNodeRename.NameProblem(newName);
            if (problem != null) return problem;
            for (int i = 0; i < target.nodes.Count; i++)
                if (i != edited && target.nodes[i].parent == node.parent && target.nodes[i].name == newName)
                    return $"'{newName}' already names a node beside it";
            return ReparentBlockedBy();
#else
            return "Writing into an FBX needs the FBX Exporter package (com.unity.formats.fbx)";
#endif
        }

        void StartRename()
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (target == null || edited <= 0 || edited >= target.nodes.Count || RenameBlockedBy() != null) return;
            string modelPath = target.fbxPath;
            var node = target.nodes[edited];
            string path = CollisionHierarchyAnalyzer.RelativePath(target.model.transform, node.model);
            string oldName = node.name, name = newName;
            var changes = new[] { new FbxNodeRename.Change(path, name) };
            FbxNodeRename.Outcome outcome = null;
            Run(new UiJob("Pivot")
                .AtOnce($"Renaming '{oldName}' to '{name}' in {System.IO.Path.GetFileName(modelPath)} (this holds the editor)",
                    () => outcome = FbxNodeRename.Apply(modelPath, changes))
                .Then((_, error) =>
                {
                    if (error != null)
                    {
                        resultState = UiState.Error;
                        resultLine = $"'{oldName}' was not renamed: {error.Message}";
                        UvtLog.Error("[Pivot] " + error);
                    }
                    else if (outcome == null) { resultState = UiState.NotRun; resultLine = "Cancelled: nothing changed"; }
                    else if (!outcome.Done) { resultState = UiState.Error; resultLine = $"'{oldName}' was not renamed: {outcome.refusal}"; }
                    else
                    {
                        resultState = outcome.warnings.Count > 0 ? UiState.Warning : UiState.Ok;
                        resultLine = $"'{oldName}' renamed to '{name}'; {outcome.rebound.Count} scene/prefab file(s) rebound"
                            + (outcome.warnings.Count > 0 ? "; " + string.Join("; ", outcome.warnings) : "");
                        Context?.RefreshShown();
                    }
                    newNameFor = null;
                    stale = true;
                    Repaint();
                    SceneView.RepaintAll();
                }));
#endif
        }

        // The picked part's parent: another node of the model (not one below it), set in the FBX.
        void DrawParent()
        {
            var node = target.nodes[edited];
            parentChoices.Clear();
            var labels = new List<string>();
            for (int i = 0; i < target.nodes.Count; i++)
            {
                if (i == node.parent || Below(i, edited)) continue;
                parentChoices.Add(i);
                labels.Add(new string(' ', target.nodes[i].depth * 2) + target.nodes[i].name);
            }
            if (parentChoices.Count == 0) return;
            int at = Mathf.Max(0, parentChoices.IndexOf(newParent));
            at = UiFields.Popup("Move under", "The node the picked part goes under, keeping its place in the scene. The root stands for the model's top.", at, labels.ToArray());
            newParent = parentChoices[at];
            if (UiActions.Button($"Move '{node.name}' under '{target.nodes[newParent].name}' in FBX", ReparentTooltip, UiRole.Neutral, ReparentBlockedBy()))
                Later(StartReparent);
        }

        // Whether node i is node ancestor itself or below it.
        bool Below(int i, int ancestor)
        {
            for (; i >= 0; i = target.nodes[i].parent)
                if (i == ancestor) return true;
            return false;
        }

        const string ReparentTooltip =
            "Moves the picked part under another node in the FBX: it keeps its place in the scene (its translation, rotation and scaling " +
            "are set for the new parent). The scenes and prefabs that use the model are rebound to the moved objects. Refused where an " +
            "instance overrides the place of the part or of a node between its old and new parent. The file cannot be undone.";

        string ReparentBlockedBy()
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (JobBlockedBy != null) return JobBlockedBy;
            if (target.blockedBy != null) return target.blockedBy;
            return PivotMove.IsNoMove(pivot, Bounds) ? null : "Apply or reset the pivot first: one change of the file at a time";
#else
            return "Writing into an FBX needs the FBX Exporter package (com.unity.formats.fbx)";
#endif
        }

        void StartReparent()
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (target == null || edited <= 0 || newParent < 0 || newParent >= target.nodes.Count || ReparentBlockedBy() != null) return;
            string modelPath = target.fbxPath;
            var node = target.nodes[edited];
            var parent = target.nodes[newParent];
            string path = CollisionHierarchyAnalyzer.RelativePath(target.model.transform, node.model);
            string parentPath = CollisionHierarchyAnalyzer.RelativePath(target.model.transform, parent.model);
            string nodeName = node.name, parentName = parent.name;
            FbxNodeRename.Outcome outcome = null;
            Run(new UiJob("Pivot")
                .AtOnce($"Moving '{nodeName}' under '{parentName}' in {System.IO.Path.GetFileName(modelPath)} (this holds the editor)",
                    () => outcome = FbxNodeRename.Reparent(modelPath, path, parentPath))
                .Then((_, error) =>
                {
                    if (error != null)
                    {
                        resultState = UiState.Error;
                        resultLine = $"'{nodeName}' was not moved: {error.Message}";
                        UvtLog.Error("[Pivot] " + error);
                    }
                    else if (outcome == null) { resultState = UiState.NotRun; resultLine = "Cancelled: nothing changed"; }
                    else if (!outcome.Done) { resultState = UiState.Error; resultLine = $"'{nodeName}' was not moved: {outcome.refusal}"; }
                    else
                    {
                        resultState = outcome.warnings.Count > 0 ? UiState.Warning : UiState.Ok;
                        resultLine = $"'{nodeName}' moved under '{parentName}'; {outcome.rebound.Count} scene/prefab file(s) rebound"
                            + (outcome.warnings.Count > 0 ? "; " + string.Join("; ", outcome.warnings) : "");
                        Context?.RefreshShown();
                    }
                    newParent = -1;
                    stale = true;
                    Repaint();
                    SceneView.RepaintAll();
                }));
#endif
        }

        void DrawNodeRow(int index)
        {
            var node = target.nodes[index];
            var row = GUILayoutUtility.GetRect(0f, UiTheme.RowHeight, GUILayout.ExpandWidth(true));
            float indent = node.depth * UiTheme.CheckWidth;
            if (node.children > 0)
            {
                bool open = !folded.Contains(node.path);
                bool now = EditorGUI.Foldout(new Rect(row.x + indent, row.y, UiTheme.CheckWidth, row.height), open, GUIContent.none, true);
                if (now != open)
                {
                    if (now) folded.Remove(node.path);
                    else folded.Add(node.path);
                }
            }
            var label = new Rect(row.x + indent + UiTheme.CheckWidth, row.y, Mathf.Max(0f, row.width - indent - UiTheme.CheckWidth), row.height);
            string kind = index == 0 ? "root" : node.hasMesh ? "mesh" : "group";
            var content = new GUIContent($"{node.name}  ({kind})", index == 0
                ? "The model's root: its pivot is the model's. Moving it moves every mesh of the file."
                : $"'{node.path}': click to place its pivot.");
            bool chosen = GUI.Toggle(label, index == edited, content, index == edited ? EditorStyles.boldLabel : EditorStyles.label);
            if (chosen && index != edited) Later(() => PickNode(index));
        }

        void DrawPivot()
        {
            UiSection.Draw("New pivot", () =>
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    UiFields.Label("Pick", "How the new pivot is picked in the 3D view and the Scene view.");
                    int chosen = UiActions.Segments((int)snap, SnapOptions);
                    if (chosen != (int)snap)
                    {
                        snap = (Snap)chosen;
                        hoverVertex = hoverBounds = previewHover = -1;
                        Repaint();
                        SceneView.RepaintAll();
                    }
                    GUILayout.FlexibleSpace();
                }
                UiStatus.Note(SnapHints[(int)snap]);

                using (new EditorGUILayout.HorizontalScope())
                {
                    UiStatus.Swatch(PivotPalette.Current, "Current", $"Where the pivot of '{Node.name}' is now, (0, 0, 0) in its space.", true);
                    UiStatus.Swatch(PivotPalette.Pending, "New", "Where the pivot moves to.", true);
                    if (snap != Snap.Free) UiStatus.Swatch(snap == Snap.Vertex ? PivotPalette.Vertex : PivotPalette.BoundsPoint,
                        snap == Snap.Vertex ? "Vertices" : "Box points", "What a click picks.", true);
                    GUILayout.FlexibleSpace();
                }
                var typed = UiFields.Vector("New pivot", $"Where the new pivot stands, against the current one, in the space of '{Node.name}'. Zero leaves it where it is.", pivot);
                if (typed != pivot) SetPivot(typed);

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (UiActions.Button("Bottom Centre", "The centre of the bounds' bottom face: where a prop stands on the ground."))
                        SetPivot(new Vector3(Bounds.center.x, Bounds.min.y, Bounds.center.z));
                    if (UiActions.Button("Centre", "The centre of the bounds."))
                        SetPivot(Bounds.center);
                    if (UiActions.Button("Reset", "Back to the pivot the node has now.", UiRole.Neutral,
                            PivotMove.IsNoMove(pivot, Bounds) ? "The new pivot is the current one" : null))
                        SetPivot(Vector3.zero);
                }
                if (!PivotMove.IsNoMove(pivot, Bounds))
                    UiStatus.Note($"The pivot moves by {PivotMove.Format(pivot)}; nothing moves in the scene.");

                if (UiSection.Fold("Pivot.Axes", "Bounds per axis", false, "min, centre or max along X, Y, Z"))
                    for (int axis = 0; axis < 3; axis++) DrawAlong(axis);
            }, "The point the picked node's pivot moves to. Pick it in the 3D view or the Scene view, or type it.");
        }

        // One axis of the bounds: its minimum, centre or maximum, the pressed one where the pivot stands.
        void DrawAlong(int axis)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                UiFields.Label(AxisNames[axis], $"Put the pivot at the bounds' minimum, centre or maximum along {AxisNames[axis]}; the other axes stay.");
                int at = PivotMove.AtAlong(Bounds, axis, pivot[axis]);
                int pressed = UiActions.SegmentPressed(at, AlongOptions);
                if (pressed >= 0)
                {
                    var next = pivot;
                    next[axis] = PivotMove.Along(Bounds, axis, pressed);
                    SetPivot(next);
                }
                GUILayout.FlexibleSpace();
            }
        }

        const string WriteTooltip =
            "Writes the new pivot into the FBX. The root's: every mesh's points move against the model's root (faces, UVs, normals and nodes kept). " +
            "A part's: its node moves to the pivot, its points and those of its _COL children move back, and its other children stay where they are; " +
            "checked by a trial import before the file is replaced. The model's instances in the open scenes and in prefab assets move so " +
            "that nothing moves on screen. The FBX write and its import hold the editor while they run; the file cannot be undone.";

        string WriteBlockedBy()
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (JobBlockedBy != null) return JobBlockedBy;
            if (target.blockedBy != null) return target.blockedBy;
            if (PivotMove.IsNoMove(pivot, Bounds)) return "Pick the new pivot first: click a point in the 3D view or the Scene view";
            return null;
#else
            return "Writing into an FBX needs the FBX Exporter package (com.unity.formats.fbx)";
#endif
        }

        void SetPivot(Vector3 value)
        {
            if (value == pivot) return;
            pivot = value;
            resultLine = null;
            Repaint();
            SceneView.RepaintAll();
        }

        // ── The write ──

        void StartWrite()
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (target == null || WriteBlockedBy() != null) return;
            // In steps, so the editor never waits on all of it: the scenes and the project's prefabs are read a
            // few a frame (with progress and Cancel); the FBX write, its import and the few prefabs and scene
            // objects that follow it hold the editor, with nothing in between that could change the instances.
            var writing = new PivotWriting(target, pivot, edited == 0 ? null : Node.model);
            string file = writing.File;
            Run(new UiJob("Pivot")
                .AtOnce("Checking the model", writing.Check)
                .InSlices("Finding the scenes' and prefabs' instances of the model", writing.Scanning)
                // The instances follow the file in the same call: nothing may change between the two.
                .AtOnce($"Writing the pivot into {file} and keeping its instances in place (this holds the editor)", () =>
                {
                    writing.WriteFile();
                    writing.FinishApplying();
                })
                .Then((outcome, error) =>
                {
                    bool committed = writing.Committed;
                    // Cancelled once the file is written: its instances still follow it, at once.
                    if (committed && error == null && !writing.Over) writing.FinishApplying();
                    if (error == null)
                    {
                        resultState = writing.Over ? writing.State : UiState.NotRun;
                        resultLine = writing.Line ?? "Cancelled before the write: nothing changed";
                    }
                    else
                    {
                        resultState = UiState.Error;
                        resultLine = committed
                            ? $"'{file}' holds the moved pivot, but what followed failed: {error.Message}. Do not move it again"
                            : $"'{file}' was not written: {error.Message}";
                    }
                    if (error != null) UvtLog.Error("[Pivot] " + error);
                    writing.Dispose();
                    // Once the file is replaced the pivot is where it was asked to go: a second write would move it again.
                    if (committed)
                    {
                        pivot = Vector3.zero;
                        Context?.RefreshShown();
                    }
                    stale = true;
                    Repaint();
                    SceneView.RepaintAll();
                }));
#endif
        }

        // ── Mesh Lab's 3D view: the model as the instance shows it, in the instance root's space ──

        bool Ready => target != null && target.instance != null && !stale;

        public bool Get3DContent(List<MeshViewport3D.Item> items)
        {
            if (!Ready) return false;
            foreach (var (mesh, rootFromNode, materials) in target.shown)
                if (mesh != null) items.Add(new MeshViewport3D.Item(mesh, rootFromNode, materials));
            return items.Count > 0;
        }

        public void OnDraw3D(MeshViewport3D view)
        {
            if (!Ready) return;
            var identity = Matrix4x4.identity;
            var frame = Frame;
            float size = Mathf.Max(target.bounds.size.magnitude, 1e-3f);
            // The markers stand inside the model as often as not: drawn through it.
            bool xray = view.XRay;
            view.XRay = true;
            try
            {
                // The hierarchy: every node's pivot joined to its parent's, the one under the cursor lit.
                view.DrawLines(nodeLinks, identity, PivotPalette.Node, 1f);
                view.DrawPoints(nodePivots, identity, PivotPalette.Node, 7f);
                if (previewNode >= 0 && previewNode < nodePivots.Length)
                    view.DrawPoints(new[] { nodePivots[previewNode] }, identity, PivotPalette.Hover, 12f);

                view.DrawLines(boundsEdges, frame, PivotPalette.Bounds, 1.5f);
                if (snap == Snap.Bounds)
                {
                    view.DrawPoints(boundsPoints, frame, PivotPalette.BoundsPoint, 9f);
                    if (previewHover >= 0 && previewHover < boundsPoints.Length)
                        view.DrawPoints(new[] { boundsPoints[previewHover] }, frame, PivotPalette.Hover, 16f);
                }
                else if (snap == Snap.Vertex)
                {
                    if (Points.Length <= VertexDotsLimit) view.DrawPoints(Points, frame, PivotPalette.Vertex, 4f);
                    if (previewHover >= 0 && previewHover < Points.Length)
                        view.DrawPoints(new[] { Points[previewHover] }, frame, PivotPalette.Hover, 14f);
                }
                view.DrawLines(Cross(Vector3.zero, size * .06f), frame, PivotPalette.Current, 2f);
                view.DrawPoints(new[] { Vector3.zero }, frame, PivotPalette.Current, 10f);
                if (!PivotMove.IsNoMove(pivot, Bounds))
                {
                    view.DrawLines(new[] { Vector3.zero, pivot }, frame, PivotPalette.Pending, 1.5f);
                    view.DrawLines(Cross(pivot, size * .1f), frame, PivotPalette.Pending, 3f);
                }
                view.DrawPoints(new[] { pivot }, frame, previewDragging ? PivotPalette.Hover : PivotPalette.Pending, 16f);
            }
            finally { view.XRay = xray; }
        }

        // Hover lights the point a click takes; a click takes it; the new pivot drags (snapped as the
        // mode says). Clicks elsewhere are the viewport's (orbit, selection).
        void IUvTool3DInput.On3DInput(MeshViewport3D view, Event input)
        {
            if (!Ready || input.alt) return;
            switch (input.type)
            {
                case EventType.MouseMove:
                {
                    // A move with no button down: a drag released outside the view has ended.
                    previewDragging = false;
                    int hover = PreviewPick(view, input.mousePosition, out float snapDistance);
                    int node = NodePick(view, input.mousePosition, out float nodeDistance);
                    // The nearer of the two lights up: a click takes it.
                    if (node >= 0 && (hover < 0 || nodeDistance < snapDistance)) hover = -1;
                    else node = -1;
                    if (hover != previewHover || node != previewNode)
                    {
                        previewHover = hover;
                        previewNode = node;
                        Repaint();
                    }
                    break;
                }
                case EventType.MouseDown when input.button == 0:
                {
                    if (view.TryProject(Frame.MultiplyPoint3x4(pivot), out var at, out _) && (at - input.mousePosition).magnitude <= SnapReach)
                    {
                        previewDragging = true;
                        input.Use();
                        Repaint();
                        break;
                    }
                    int picked = PreviewPick(view, input.mousePosition, out float snapDistance);
                    int node = NodePick(view, input.mousePosition, out float nodeDistance);
                    if (node >= 0 && (picked < 0 || nodeDistance < snapDistance))
                    {
                        PickNode(node);
                        input.Use();
                        break;
                    }
                    if (picked < 0) break;
                    SetPivot(snap == Snap.Vertex ? Points[picked] : boundsPoints[picked]);
                    input.Use();
                    break;
                }
                case EventType.MouseDrag when previewDragging:
                {
                    int snapped = PreviewPick(view, input.mousePosition, out _);
                    previewHover = snapped;
                    if (snapped >= 0) SetPivot(snap == Snap.Vertex ? Points[snapped] : boundsPoints[snapped]);
                    else if (snap == Snap.Free && DragPoint(view, input.mousePosition, out var free)) SetPivot(free);
                    input.Use();
                    break;
                }
                case EventType.MouseUp when previewDragging:
                    previewDragging = false;
                    input.Use();
                    Repaint();
                    break;
            }
        }

        // The bounds point (BBox) or vertex (Vertex) nearest the cursor within reach, and how far; -1 for none or in Free mode.
        int PreviewPick(MeshViewport3D view, Vector2 cursor, out float distance)
        {
            distance = float.MaxValue;
            if (snap == Snap.Free) return -1;
            return ProjectedNearest(view, snap == Snap.Vertex ? Points : boundsPoints, Frame, cursor, -1, out distance);
        }

        // The pivot of a node other than the picked one nearest the cursor within reach, and how far; -1 for none.
        int NodePick(MeshViewport3D view, Vector2 cursor, out float distance)
            => ProjectedNearest(view, nodePivots, Matrix4x4.identity, cursor, edited, out distance);

        int ProjectedNearest(MeshViewport3D view, Vector3[] points, Matrix4x4 frame, Vector2 cursor, int skip, out float distance)
        {
            screen.Clear();
            for (int i = 0; i < points.Length; i++)
                screen.Add(i != skip && view.TryProject(frame.MultiplyPoint3x4(points[i]), out var at, out _) ? at : new Vector2(float.MaxValue, float.MaxValue));
            int nearest = PivotMove.Nearest(screen, cursor, SnapReach);
            distance = nearest >= 0 ? (screen[nearest] - cursor).magnitude : float.MaxValue;
            return nearest;
        }

        // Where the cursor's ray meets the plane through the new pivot facing the camera, in the picked node's space.
        bool DragPoint(MeshViewport3D view, Vector2 cursor, out Vector3 point)
        {
            point = pivot;
            var frame = Frame;
            var shown = frame.MultiplyPoint3x4(pivot);
            if (Mathf.Abs(frame.determinant) < 1e-12f || !view.TryProject(shown, out var at, out _) || !view.TryScreenRay(at, out _, out var facing)
                || !view.TryScreenRay(cursor, out var origin, out var direction)) return false;
            var plane = new Plane(-facing, shown);
            if (!plane.Raycast(new Ray(origin, direction), out float distance)) return false;
            point = frame.inverse.MultiplyPoint3x4(origin + direction * distance);
            return true;
        }

        static Vector3[] Cross(Vector3 at, float half) => new[]
        {
            at - Vector3.right * half, at + Vector3.right * half,
            at - Vector3.up * half, at + Vector3.up * half,
            at - Vector3.forward * half, at + Vector3.forward * half,
        };

        // The 12 edges of a box as point pairs.
        static void BoxEdges(Bounds bounds, List<Vector3> pairs)
        {
            pairs.Clear();
            Vector3 min = bounds.min, max = bounds.max;
            for (int axis = 0; axis < 3; axis++)
            {
                int u = (axis + 1) % 3, v = (axis + 2) % 3;
                for (int a = 0; a < 2; a++)
                    for (int b = 0; b < 2; b++)
                    {
                        var from = min;
                        from[u] = a == 0 ? min[u] : max[u];
                        from[v] = b == 0 ? min[v] : max[v];
                        var to = from;
                        to[axis] = max[axis];
                        pairs.Add(from);
                        pairs.Add(to);
                    }
            }
        }

        // ── Scene view ──

        public override void OnSceneGUI(SceneView sv)
        {
            if (!Ready)
            {
                ShowUnityTools();
                return;
            }
            var root = target.instance;
            var rootToWorld = root.localToWorldMatrix;
            var toWorld = rootToWorld * Frame;
            var e = Event.current;
            HideUnityTools();

            DrawNodePivots(rootToWorld, e);
            using (new Handles.DrawingScope(PivotPalette.Bounds, toWorld))
                Handles.DrawWireCube(Bounds.center, Bounds.size);

            var current = toWorld.MultiplyPoint3x4(Vector3.zero);
            var world = toWorld.MultiplyPoint3x4(pivot);
            if (e.type == EventType.Repaint)
            {
                Handles.color = PivotPalette.Current;
                Handles.SphereHandleCap(0, current, Quaternion.identity, HandleUtility.GetHandleSize(current) * .2f, EventType.Repaint);
                Handles.Label(current, $"  {Node.name}: current pivot", EditorStyles.whiteMiniLabel);
                if (!PivotMove.IsNoMove(pivot, Bounds))
                {
                    Handles.color = PivotPalette.Pending;
                    Handles.DrawDottedLine(current, world, 4f);
                    Handles.SphereHandleCap(0, world, Quaternion.identity, HandleUtility.GetHandleSize(world) * .24f, EventType.Repaint);
                    Handles.Label(world, "  New pivot", EditorStyles.whiteBoldLabel);
                }
            }

            if (snap == Snap.Bounds) DrawBoundsPoints(sv, toWorld, e);
            if (snap == Snap.Vertex) VertexPicking(sv, toWorld, e);

            EditorGUI.BeginChangeCheck();
            var rotation = Tools.pivotRotation == PivotRotation.Local ? toWorld.rotation : Quaternion.identity;
            var dragged = Handles.PositionHandle(world, rotation);
            if (EditorGUI.EndChangeCheck() && Mathf.Abs(toWorld.determinant) > 1e-12f)
                SetPivot(Snapped(toWorld.inverse.MultiplyPoint3x4(dragged), toWorld, e.mousePosition));
        }

        // Every node's pivot joined to its parent's; a click on one picks that node.
        void DrawNodePivots(Matrix4x4 rootToWorld, Event e)
        {
            if (e.type == EventType.Repaint)
                using (new Handles.DrawingScope(PivotPalette.Node, rootToWorld))
                    for (int i = 0; i + 1 < nodeLinks.Count; i += 2) Handles.DrawLine(nodeLinks[i], nodeLinks[i + 1]);
            for (int i = 0; i < nodePivots.Length; i++)
            {
                if (i == edited) continue;
                var at = rootToWorld.MultiplyPoint3x4(nodePivots[i]);
                float size = HandleUtility.GetHandleSize(at) * .06f;
                Handles.color = PivotPalette.Node;
                int node = i;
                if (Handles.Button(at, Quaternion.identity, size, size * 1.6f, Handles.DotHandleCap)) Later(() => PickNode(node));
            }
        }

        // The 27 points of the bounds as buttons, the one under the cursor larger and lit.
        void DrawBoundsPoints(SceneView sv, Matrix4x4 toWorld, Event e)
        {
            if (e.type == EventType.MouseMove)
            {
                Project(boundsPoints, toWorld);
                int hover = PivotMove.Nearest(screen, e.mousePosition, SnapReach);
                if (hover != hoverBounds)
                {
                    hoverBounds = hover;
                    sv.Repaint();
                }
            }
            for (int i = 0; i < boundsPoints.Length; i++)
            {
                var at = toWorld.MultiplyPoint3x4(boundsPoints[i]);
                float size = HandleUtility.GetHandleSize(at) * (i == hoverBounds ? .14f : .09f);
                Handles.color = i == hoverBounds ? PivotPalette.Hover : PivotPalette.BoundsPoint;
                if (Handles.Button(at, Quaternion.identity, size, size * 1.4f, Handles.DotHandleCap)) SetPivot(boundsPoints[i]);
            }
        }

        // The vertex under the cursor is marked; a click puts the pivot on it. The click is the tab's,
        // not the selection's, while the cursor is over the model.
        void VertexPicking(SceneView sv, Matrix4x4 toWorld, Event e)
        {
            int control = GUIUtility.GetControlID(FocusType.Passive);
            if (e.type == EventType.Layout) HandleUtility.AddDefaultControl(control);
            if (e.type == EventType.MouseMove)
            {
                int hover = NearestVertex(toWorld, e.mousePosition);
                if (hover != hoverVertex)
                {
                    hoverVertex = hover;
                    sv.Repaint();
                }
            }
            if (hoverVertex >= Points.Length) hoverVertex = -1;
            if (hoverVertex >= 0 && e.type == EventType.Repaint)
            {
                var at = toWorld.MultiplyPoint3x4(Points[hoverVertex]);
                Handles.color = PivotPalette.Hover;
                Handles.DotHandleCap(0, at, Quaternion.identity, HandleUtility.GetHandleSize(at) * .1f, EventType.Repaint);
            }
            if (e.type == EventType.MouseDown && e.button == 0 && !e.alt && HandleUtility.nearestControl == control && hoverVertex >= 0)
            {
                SetPivot(Points[hoverVertex]);
                e.Use();
            }
        }

        // A dragged pivot (root space) snapped as the mode says: to the nearest bounds point or vertex on screen within reach.
        Vector3 Snapped(Vector3 local, Matrix4x4 toWorld, Vector2 cursor)
        {
            switch (snap)
            {
                case Snap.Bounds:
                {
                    var at = HandleUtility.WorldToGUIPoint(toWorld.MultiplyPoint3x4(local));
                    Project(boundsPoints, toWorld);
                    int nearest = PivotMove.Nearest(screen, at, SnapReach);
                    return nearest >= 0 ? boundsPoints[nearest] : local;
                }
                case Snap.Vertex:
                {
                    int nearest = NearestVertex(toWorld, cursor);
                    return nearest >= 0 ? Points[nearest] : local;
                }
                default:
                    return local;
            }
        }

        int NearestVertex(Matrix4x4 toWorld, Vector2 cursor)
        {
            Project(Points, toWorld);
            return PivotMove.Nearest(screen, cursor, SnapReach);
        }

        // Root-space points on screen; a point behind the camera stands far off screen.
        void Project(Vector3[] points, Matrix4x4 toWorld)
        {
            screen.Clear();
            var camera = Camera.current;
            foreach (var point in points)
            {
                var at = toWorld.MultiplyPoint3x4(point);
                bool behind = camera != null && camera.WorldToViewportPoint(at).z <= 0f;
                screen.Add(behind ? new Vector2(float.MaxValue, float.MaxValue) : HandleUtility.WorldToGUIPoint(at));
            }
        }

        // Unity's own move handle stands on the same pivot: it is hidden while the tab's is shown.
        void HideUnityTools()
        {
            if (toolsHidden) return;
            toolsWereHidden = Tools.hidden;
            Tools.hidden = true;
            toolsHidden = true;
        }

        void ShowUnityTools()
        {
            if (!toolsHidden) return;
            Tools.hidden = toolsWereHidden;
            toolsHidden = false;
        }
    }
}
