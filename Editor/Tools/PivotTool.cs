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

        /// <summary>The new pivot in the model root's space: zero is where it is now.</summary>
        Vector3 pivot;

        // ── The Scene view ──
        readonly List<Vector2> screen = new List<Vector2>();
        int hoverVertex = -1;
        int hoverBounds = -1;

        // ── Mesh Lab's 3D view ──
        int previewHover = -1;   // a bounds point (BBox) or a vertex (Vertex) under the cursor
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
            hoverVertex = hoverBounds = previewHover = -1;
            previewDragging = false;
            var selected = Selection.activeGameObject;
            if (selected == null && Context != null)
                selected = Context.LodGroup != null ? Context.LodGroup.gameObject : Context.StandaloneRoot;
            var instance = PivotMove.InstanceOf(selected, out var model, out string fbxPath, out noTarget);
            if (instance == null)
            {
                target = null;
                boundsPoints = Array.Empty<Vector3>();
                boundsEdges.Clear();
                return;
            }
            // The same model again (after a write, a refresh) keeps the point being placed; another starts at its pivot.
            bool same = target != null && target.instance == instance && target.model == model;
            target = PivotMove.Read(instance, model, fbxPath);
            boundsPoints = PivotMove.BoundsPoints(target.bounds);
            BoxEdges(target.bounds, boundsEdges);
            if (!same)
            {
                pivot = Vector3.zero;
                resultLine = null;
            }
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
                    UiStatus.Swatch(PivotPalette.Current, "Current", "Where the pivot is now: the instance's root, (0, 0, 0).", true);
                    UiStatus.Swatch(PivotPalette.Pending, "New", "Where the pivot moves to.", true);
                    if (snap != Snap.Free) UiStatus.Swatch(snap == Snap.Vertex ? PivotPalette.Vertex : PivotPalette.BoundsPoint,
                        snap == Snap.Vertex ? "Vertices" : "Box points", "What a click picks.", true);
                    GUILayout.FlexibleSpace();
                }
                var typed = UiFields.Vector("New pivot", "Where the new pivot stands, against the current one, in the instance root's space. Zero leaves it where it is.", pivot);
                if (typed != pivot) SetPivot(typed);

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (UiActions.Button("Bottom Centre", "The centre of the bounds' bottom face: where a prop stands on the ground."))
                        SetPivot(new Vector3(target.bounds.center.x, target.bounds.min.y, target.bounds.center.z));
                    if (UiActions.Button("Centre", "The centre of the bounds."))
                        SetPivot(target.bounds.center);
                    if (UiActions.Button("Reset", "Back to the pivot the model has now.", UiRole.Neutral,
                            PivotMove.IsNoMove(pivot, target.bounds) ? "The new pivot is the current one" : null))
                        SetPivot(Vector3.zero);
                }
                if (!PivotMove.IsNoMove(pivot, target.bounds))
                    UiStatus.Note($"The pivot moves by {PivotMove.Format(pivot)}; nothing moves in the scene.");

                if (UiSection.Fold("Pivot.Axes", "Bounds per axis", false, "min, centre or max along X, Y, Z"))
                    for (int axis = 0; axis < 3; axis++) DrawAlong(axis);
            }, "The point the model's root will stand on. Pick it in the 3D view or the Scene view, or type it.");
        }

        // One axis of the bounds: its minimum, centre or maximum, the pressed one where the pivot stands.
        void DrawAlong(int axis)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                UiFields.Label(AxisNames[axis], $"Put the pivot at the bounds' minimum, centre or maximum along {AxisNames[axis]}; the other axes stay.");
                int at = PivotMove.AtAlong(target.bounds, axis, pivot[axis]);
                int pressed = UiActions.SegmentPressed(at, AlongOptions);
                if (pressed >= 0)
                {
                    var next = pivot;
                    next[axis] = PivotMove.Along(target.bounds, axis, pressed);
                    SetPivot(next);
                }
                GUILayout.FlexibleSpace();
            }
        }

        const string WriteTooltip =
            "Writes the new pivot into the FBX: every mesh's points move against the model's root (faces, UVs, normals and nodes kept), " +
            "checked by a trial import before the file is replaced. The model's instances in the open scenes and in prefab assets move so " +
            "that nothing moves on screen. The FBX write and its import hold the editor while they run; the file cannot be undone.";

        string WriteBlockedBy()
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (JobBlockedBy != null) return JobBlockedBy;
            if (target.blockedBy != null) return target.blockedBy;
            if (PivotMove.IsNoMove(pivot, target.bounds)) return "Pick the new pivot first: click a point in the 3D view or the Scene view";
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
            var writing = new PivotWriting(target, pivot);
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
            float size = Mathf.Max(target.bounds.size.magnitude, 1e-3f);
            // The markers stand inside the model as often as not: drawn through it.
            bool xray = view.XRay;
            view.XRay = true;
            try
            {
                view.DrawLines(boundsEdges, identity, PivotPalette.Bounds, 1.5f);
                if (snap == Snap.Bounds)
                {
                    view.DrawPoints(boundsPoints, identity, PivotPalette.BoundsPoint, 9f);
                    if (previewHover >= 0 && previewHover < boundsPoints.Length)
                        view.DrawPoints(new[] { boundsPoints[previewHover] }, identity, PivotPalette.Hover, 16f);
                }
                else if (snap == Snap.Vertex)
                {
                    if (target.points.Length <= VertexDotsLimit) view.DrawPoints(target.points, identity, PivotPalette.Vertex, 4f);
                    if (previewHover >= 0 && previewHover < target.points.Length)
                        view.DrawPoints(new[] { target.points[previewHover] }, identity, PivotPalette.Hover, 14f);
                }
                view.DrawLines(Cross(Vector3.zero, size * .06f), identity, PivotPalette.Current, 2f);
                view.DrawPoints(new[] { Vector3.zero }, identity, PivotPalette.Current, 10f);
                if (!PivotMove.IsNoMove(pivot, target.bounds))
                {
                    view.DrawLines(new[] { Vector3.zero, pivot }, identity, PivotPalette.Pending, 1.5f);
                    view.DrawLines(Cross(pivot, size * .1f), identity, PivotPalette.Pending, 3f);
                }
                view.DrawPoints(new[] { pivot }, identity, previewDragging ? PivotPalette.Hover : PivotPalette.Pending, 16f);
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
                    int hover = PreviewPick(view, input.mousePosition);
                    if (hover != previewHover)
                    {
                        previewHover = hover;
                        Repaint();
                    }
                    break;
                }
                case EventType.MouseDown when input.button == 0:
                {
                    if (view.TryProject(pivot, out var at, out _) && (at - input.mousePosition).magnitude <= SnapReach)
                    {
                        previewDragging = true;
                        input.Use();
                        Repaint();
                        break;
                    }
                    int picked = PreviewPick(view, input.mousePosition);
                    if (picked < 0) break;
                    SetPivot(snap == Snap.Vertex ? target.points[picked] : boundsPoints[picked]);
                    input.Use();
                    break;
                }
                case EventType.MouseDrag when previewDragging:
                {
                    int snapped = PreviewPick(view, input.mousePosition);
                    previewHover = snapped;
                    if (snapped >= 0) SetPivot(snap == Snap.Vertex ? target.points[snapped] : boundsPoints[snapped]);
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

        // The bounds point (BBox) or vertex (Vertex) nearest the cursor within reach; -1 for none or in Free mode.
        int PreviewPick(MeshViewport3D view, Vector2 cursor)
        {
            if (snap == Snap.Free) return -1;
            var points = snap == Snap.Vertex ? target.points : boundsPoints;
            screen.Clear();
            foreach (var point in points)
                screen.Add(view.TryProject(point, out var at, out _) ? at : new Vector2(float.MaxValue, float.MaxValue));
            return PivotMove.Nearest(screen, cursor, SnapReach);
        }

        // Where the cursor's ray meets the plane through the new pivot facing the camera.
        bool DragPoint(MeshViewport3D view, Vector2 cursor, out Vector3 point)
        {
            point = pivot;
            if (!view.TryProject(pivot, out var at, out _) || !view.TryScreenRay(at, out _, out var facing)
                || !view.TryScreenRay(cursor, out var origin, out var direction)) return false;
            var plane = new Plane(-facing, pivot);
            if (!plane.Raycast(new Ray(origin, direction), out float distance)) return false;
            point = origin + direction * distance;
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
            var toWorld = root.localToWorldMatrix;
            var e = Event.current;
            HideUnityTools();

            using (new Handles.DrawingScope(PivotPalette.Bounds, toWorld))
                Handles.DrawWireCube(target.bounds.center, target.bounds.size);

            var current = root.position;
            var world = toWorld.MultiplyPoint3x4(pivot);
            if (e.type == EventType.Repaint)
            {
                Handles.color = PivotPalette.Current;
                Handles.SphereHandleCap(0, current, Quaternion.identity, HandleUtility.GetHandleSize(current) * .2f, EventType.Repaint);
                Handles.Label(current, "  Current pivot", EditorStyles.whiteMiniLabel);
                if (!PivotMove.IsNoMove(pivot, target.bounds))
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
            var rotation = Tools.pivotRotation == PivotRotation.Local ? root.rotation : Quaternion.identity;
            var dragged = Handles.PositionHandle(world, rotation);
            if (EditorGUI.EndChangeCheck()) SetPivot(Snapped(root.InverseTransformPoint(dragged), toWorld, e.mousePosition));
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
            if (hoverVertex >= target.points.Length) hoverVertex = -1;
            if (hoverVertex >= 0 && e.type == EventType.Repaint)
            {
                var at = toWorld.MultiplyPoint3x4(target.points[hoverVertex]);
                Handles.color = PivotPalette.Hover;
                Handles.DotHandleCap(0, at, Quaternion.identity, HandleUtility.GetHandleSize(at) * .1f, EventType.Repaint);
            }
            if (e.type == EventType.MouseDown && e.button == 0 && !e.alt && HandleUtility.nearestControl == control && hoverVertex >= 0)
            {
                SetPivot(target.points[hoverVertex]);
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
                    return nearest >= 0 ? target.points[nearest] : local;
                }
                default:
                    return local;
            }
        }

        int NearestVertex(Matrix4x4 toWorld, Vector2 cursor)
        {
            Project(target.points, toWorld);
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
