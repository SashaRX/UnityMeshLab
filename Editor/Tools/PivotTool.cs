// PivotTool.cs — the Pivot tab: a model's pivot moved in its FBX.
//
// The tab works on an instance of an FBX model in a scene (the selection, else the model Mesh Lab
// shows). The new pivot is a point in the model root's space: dragged with a handle in the Scene
// view, typed, or snapped to the model's bounds (each axis at its minimum, centre or maximum: the
// corners, the middles of the edges, the centres of the faces and the centre) or to a vertex of
// its meshes. Move Pivot writes it into the FBX (PivotMove): every mesh's points move against the
// root, and the objects that show the model are moved so that nothing moves in the scene.
//
// The target is read on an event (selection, refresh, hierarchy), never on a repaint.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool("pivot", MeshLabLibraries.Assets)]
    internal sealed class PivotTool : MeshLabTab, IUvToolWindowPreferences
    {
        public override string ToolName => "Pivot";
        public override string ToolId => "pivot";
        public override int ToolOrder => 42;

        internal enum Snap { Free, Bounds, Vertex }

        static readonly GUIContent[] SnapOptions =
        {
            new GUIContent("Free", "The handle moves freely; type a position for an exact one."),
            new GUIContent("Bounds", "The handle snaps to the model's bounds: corners, middles of edges, centres of faces and the centre. Click a dot to put the pivot there."),
            new GUIContent("Vertex", "The handle snaps to the vertex nearest the cursor. Click in the Scene view to put the pivot on the vertex under the cursor."),
        };

        static readonly GUIContent[] AlongOptions =
        {
            new GUIContent("Min", "The bounds' minimum along this axis."),
            new GUIContent("Centre", "The bounds' centre along this axis."),
            new GUIContent("Max", "The bounds' maximum along this axis."),
        };

        static readonly string[] AxisNames = { "X", "Y", "Z" };

        /// <summary>How near the cursor (in points of the Scene view) a point snaps.</summary>
        const float SnapReach = 14f;

        Snap snap = Snap.Bounds;

        // ── What the tab works on, read on an event ──
        PivotTarget target;
        string noTarget;
        bool stale = true;
        Vector3[] boundsPoints = Array.Empty<Vector3>();

        /// <summary>The new pivot in the model root's space: zero is where it is now.</summary>
        Vector3 pivot;

        // ── The Scene view ──
        readonly List<Vector2> screen = new List<Vector2>();
        int hoverVertex = -1;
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
            hoverVertex = -1;
            var selected = Selection.activeGameObject;
            if (selected == null && Context != null)
                selected = Context.LodGroup != null ? Context.LodGroup.gameObject : Context.StandaloneRoot;
            var instance = PivotMove.InstanceOf(selected, out var model, out string fbxPath, out noTarget);
            if (instance == null)
            {
                target = null;
                boundsPoints = Array.Empty<Vector3>();
                return;
            }
            // The same model again (after a write, a refresh) keeps the point being placed; another starts at its pivot.
            bool same = target != null && target.instance == instance && target.model == model;
            target = PivotMove.Read(instance, model, fbxPath);
            boundsPoints = PivotMove.BoundsPoints(target.bounds);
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
            if (UiActions.Primary("Move Pivot in FBX", WriteTooltip, WriteBlockedBy()))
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
                    UiFields.Label("Snap", "What the handle in the Scene view snaps to while it is dragged.");
                    int chosen = UiActions.Segments((int)snap, SnapOptions);
                    if (chosen != (int)snap)
                    {
                        snap = (Snap)chosen;
                        hoverVertex = -1;
                        SceneView.RepaintAll();
                    }
                    GUILayout.FlexibleSpace();
                }

                var typed = pivot;
                UiFields.NumberRow("Position", "Where the new pivot stands, in the model root's space (from the pivot it has now). Zero leaves it where it is.", () =>
                {
                    typed.x = UiFields.Number("X", typed.x);
                    typed.y = UiFields.Number("Y", typed.y);
                    typed.z = UiFields.Number("Z", typed.z);
                });
                if (typed != pivot) SetPivot(typed);

                for (int axis = 0; axis < 3; axis++) DrawAlong(axis);

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (UiActions.Button("Bottom Centre", "The centre of the bounds' bottom face: where a prop stands on the ground."))
                        SetPivot(new Vector3(target.bounds.center.x, target.bounds.min.y, target.bounds.center.z));
                    if (UiActions.Button("Centre", "The centre of the bounds."))
                        SetPivot(target.bounds.center);
                    if (UiActions.Button("Current", "Back to the pivot the model has now.", UiRole.Neutral,
                            PivotMove.IsNoMove(pivot, target.bounds) ? "The pivot is where it is now" : null))
                        SetPivot(Vector3.zero);
                }
                if (!PivotMove.IsNoMove(pivot, target.bounds))
                    UiStatus.Note($"Every mesh moves by {PivotMove.Format(-pivot)} against the root; the objects that show the model move by {PivotMove.Format(pivot)}.");
            }, "The point the model's root will stand on. Drag the handle in the Scene view, type it, or snap it to the bounds or a vertex.");
        }

        // One axis of the bounds: its minimum, centre or maximum, the pressed one where the pivot stands.
        void DrawAlong(int axis)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                UiFields.Label("Bounds " + AxisNames[axis], $"Put the pivot at the bounds' minimum, centre or maximum along {AxisNames[axis]}; the other axes stay.");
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
            if (PivotMove.IsNoMove(pivot, target.bounds)) return "Move the pivot first: drag the handle in the Scene view, or pick a point of the bounds";
            return null;
#else
            return "Writing into an FBX needs the FBX Exporter package (com.unity.formats.fbx)";
#endif
        }

        void SetPivot(Vector3 value)
        {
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
            var writing = target;
            var moved = pivot;
            string line = null;
            var state = UiState.Error;
            bool committed = false;
            string file = System.IO.Path.GetFileName(writing.fbxPath);
            Run(new UiJob("Pivot")
                .AtOnce($"Writing the pivot into {file} (the FBX write and its import hold the editor)",
                    () => line = PivotMove.Write(writing, moved, out state, out committed))
                .Then((outcome, error) =>
                {
                    resultState = error != null ? UiState.Error : outcome == UiJobOutcome.Done ? state : UiState.NotRun;
                    resultLine = error == null ? outcome == UiJobOutcome.Done ? line : "Cancelled before the write"
                        : committed ? $"'{file}' holds the moved pivot, but what followed failed: {error.Message}. Do not move it again"
                        : $"'{file}' was not written: {error.Message}";
                    if (error != null) UvtLog.Error("[Pivot] " + error);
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

        // ── Scene view ──

        public override void OnSceneGUI(SceneView sv)
        {
            if (target == null || target.instance == null || stale)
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
                Handles.SphereHandleCap(0, current, Quaternion.identity, HandleUtility.GetHandleSize(current) * .12f, EventType.Repaint);
                if (!PivotMove.IsNoMove(pivot, target.bounds))
                {
                    Handles.color = PivotPalette.Pending;
                    Handles.DrawDottedLine(current, world, 4f);
                    Handles.SphereHandleCap(0, world, Quaternion.identity, HandleUtility.GetHandleSize(world) * .14f, EventType.Repaint);
                }
            }

            if (snap == Snap.Bounds) DrawBoundsPoints(toWorld);
            if (snap == Snap.Vertex) VertexPicking(sv, toWorld, e);

            EditorGUI.BeginChangeCheck();
            var rotation = Tools.pivotRotation == PivotRotation.Local ? root.rotation : Quaternion.identity;
            var dragged = Handles.PositionHandle(world, rotation);
            if (EditorGUI.EndChangeCheck()) SetPivot(Snapped(root.InverseTransformPoint(dragged), toWorld, e.mousePosition));
        }

        void DrawBoundsPoints(Matrix4x4 toWorld)
        {
            Handles.color = PivotPalette.BoundsPoint;
            foreach (var point in boundsPoints)
            {
                var at = toWorld.MultiplyPoint3x4(point);
                float size = HandleUtility.GetHandleSize(at) * .06f;
                if (Handles.Button(at, Quaternion.identity, size, size * 1.6f, Handles.DotHandleCap)) SetPivot(point);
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
                Handles.color = PivotPalette.Vertex;
                Handles.DotHandleCap(0, at, Quaternion.identity, HandleUtility.GetHandleSize(at) * .05f, EventType.Repaint);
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
