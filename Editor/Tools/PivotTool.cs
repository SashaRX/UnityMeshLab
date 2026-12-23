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
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool("pivot", MeshLabLibraries.Assets)]
    internal sealed partial class PivotTool : MeshLabTab, IUvToolWindowPreferences, IUvTool3D, IUvTool3DInput
    {
        public override string ToolName => "reStruct";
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
        // An editor event (selection, hierarchy, a hub refresh) that may or may not touch the target: the tab looks
        // whether what the read depends on changed (ReadSignature, a few microseconds a node) before it reads again.
        bool maybeStale;
        long readFor;
        // A change seen and not yet read: its signature, and until when the read waits for more changes (a drag in the
        // Scene view) to stop. Only a new change (another signature) moves the wait on; a repaint does not.
        bool pending;
        long pendingFor;
        double settleUntil;
        const double SettleSeconds = 0.3;
        // Each mesh's points as last read, kept while the model's file, its import settings and the mesh stand as they were.
        readonly Dictionary<Mesh, (Vector3[] points, int triangles, int stamp)> meshReads = new Dictionary<Mesh, (Vector3[], int, int)>();
        (GameObject model, long file) meshReadsFor;
        Vector3[] boundsPoints = Array.Empty<Vector3>();
        readonly List<Vector3> boundsEdges = new List<Vector3>();
        // The picked node's box of least volume (Find Least Box), in its space; while set, the box points and edges are its.
        MeshGeometry.OrientedBounds? leastBox;

        /// <summary>The node whose pivot is placed: an index of <see cref="PivotTarget.nodes"/>, 0 the root.</summary>
        int edited;
        /// <summary>The nodes' pivots and the lines to their parents', in the instance root's space.</summary>
        Vector3[] nodePivots = Array.Empty<Vector3>();
        // The hierarchy as edited (names, parents, new empty nodes) until Apply Names & Hierarchy, and the tree it was built from.
        PivotHierarchyDraft draft;
        string draftFor;
        /// <summary>The draft node picked in the tree; the node in rename, with its text; the row a drag stands on.</summary>
        int selectedItem, renaming = -1, dropTarget = -1, dragCandidate = -1;
        // The row under the cursor: lit, and its eye shown, as in the Hierarchy.
        int hoverItem = -1;
        // The rows picked with Ctrl / Cmd beside the picked one: their meshes go into its mesh (Merge Meshes).
        readonly HashSet<int> mergePicked = new HashSet<int>();
        string renameText;
        bool renameFocus;
        Vector2 dragFrom;
        readonly List<Vector3> nodeLinks = new List<Vector3>();
        /// <summary>Folded nodes of the tree, by draft id.</summary>
        readonly HashSet<int> folded = new HashSet<int>();
        readonly List<(int id, int depth)> treeRows = new List<(int, int)>();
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
        // Grows when the window closes: a save queued by a refused write before that does nothing after it.
        int lifetime;
        // The scenes saved before the write running now, said with its result, and the backup that holds their files as they
        // were before that save, which the write goes on in.
        List<string> savedScenes;
        FileBackup carriedBackup;

        // The hierarchy write goes on past what it can settle itself: what scenes and prefabs set on the removed nodes leaves
        // them, and the open scenes holding the model with unsaved changes are saved, then the write runs again once.

        // ── Lifecycle ──

        protected override void OnActivated()
        {
            stale = true;
            SelectionChanges(MarkStale, true);
            EditorApplication.hierarchyChanged -= MarkStale;
            EditorApplication.hierarchyChanged += MarkStale;
            SceneVisibilityManager.visibilityChanged -= Repaint;
            SceneVisibilityManager.visibilityChanged += Repaint;
            SceneView.RepaintAll();
        }

        // Leaving the tab gives back the Scene view's own handles and stops watching the selection.
        protected override void OnDeactivating()
        {
            SelectionChanges(MarkStale, false);
            EditorApplication.hierarchyChanged -= MarkStale;
            UpdateHook(Settled, false);
            SceneVisibilityManager.visibilityChanged -= Repaint;
            ShowUnityTools();
            SaveWindowPreferences();
            SceneView.RepaintAll();
        }

        protected override void OnClosing()
        {
            lifetime++;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            EndCarriedBackup();
#endif
            UpdateHook(Settled, false);
            DropElements();
            SelectionChanges(MarkStale, false);
            EditorApplication.hierarchyChanged -= MarkStale;
            SceneVisibilityManager.visibilityChanged -= Repaint;
            ShowUnityTools();
        }

        // EditorApplication.update is a static delegate field: set from a static method, as the selection's is.
        static void UpdateHook(EditorApplication.CallbackFunction handler, bool on)
        {
            EditorApplication.update -= handler;
            if (on) EditorApplication.update += handler;
        }

        // Selection.selectionChanged is a static delegate field, not an event: set from a static method.
        static void SelectionChanges(Action handler, bool on)
        {
            Selection.selectionChanged -= handler;
            if (on) Selection.selectionChanged += handler;
        }

        // The hub's refresh (the model changed, an undo or redo): read anew, whatever the signature says.
        public override void OnRefresh()
        {
            // The model changed through Mesh Lab (a mesh swapped or edited, a write, an undo): its points are read again, not
            // taken from the cache, whose stamp cannot see an edit that keeps a mesh's vertex count and bounds.
            meshReads.Clear();
            stale = true;
            Repaint();
            SceneView.RepaintAll();
        }

        void MarkStale()
        {
            maybeStale = true;
            Repaint();
            SceneView.RepaintAll();
        }

        // After an editor event: read again only what changed. The same instance with every node, mesh and placement
        // as read keeps its read (another object moved, the instance itself moved: its read is in its own space);
        // one that changes again and again (dragged) is read once the changes stop, never in every frame of a drag.
        void Recheck()
        {
            maybeStale = false;
            var selected = SelectedObject();
            var instance = PivotMove.InstanceOf(selected, out var model, out string fbxPath, out string why);
            // Another instance or model, or the model's file moved (its object kept): read anew.
            if (instance == null || target == null || target.instance != instance || target.model != model
                || !string.Equals(target.fbxPath, fbxPath, StringComparison.Ordinal))
            {
                ReadTarget(selected, instance, model, fbxPath, why);
                return;
            }
            long signature = ReadSignature(instance, model, fbxPath);
            if (signature == readFor)
            {
                // As read (or changed and back again, an undone drag): nothing to read.
                pending = false;
                UpdateHook(Settled, false);
                PickSelected(selected, target.nodes[edited].path);
                return;
            }
            // Changed: read once no change came for SettleSeconds, the old read shown meanwhile.
            if (pending && signature == pendingFor) return;
            pending = true;
            pendingFor = signature;
            settleUntil = EditorApplication.timeSinceStartup + SettleSeconds;
            WaitToSettle();
        }

        // Rechecks once no change came for SettleSeconds (EditorApplication.update only while waiting).
        void WaitToSettle()
        {
            UpdateHook(Settled, true);
        }

        void Settled()
        {
            if (EditorApplication.timeSinceStartup < settleUntil) return;
            UpdateHook(Settled, false);
            if (!pending) return;
            var selected = SelectedObject();
            var instance = PivotMove.InstanceOf(selected, out var model, out string fbxPath, out string why);
            ReadTarget(selected, instance, model, fbxPath, why);
            Repaint();
            SceneView.RepaintAll();
        }

        // What a read of the instance depends on, as one number: the model and its file, the sidecar, Prefab Mode,
        // and every node of the instance (its parent, name and placement in the instance's space, its mesh, whether
        // the mesh holds unsaved changes, its materials). Nothing of it is read from a mesh's data.
        internal static long ReadSignature(Transform instance, GameObject model, string fbxPath)
        {
            var h = new SignatureHash();
            h.Add(instance.GetInstanceID());
            h.Add(model.GetInstanceID());
            h.Add(StringComparer.Ordinal.GetHashCode(fbxPath ?? ""));
            h.Add(FileTicks(fbxPath));
            // The import settings live in the .meta: a new scale factor or compression reimports other points.
            h.Add(FileTicks(fbxPath + ".meta"));
            h.Add(FileTicks(SidecarStore.PathFor(fbxPath)));
            h.Add(PivotMove.StageBlock() != null ? 1 : 0);
            foreach (var t in instance.GetComponentsInChildren<Transform>(true))
                h.AddNode(t, t != instance);
            return h.Value;
        }

        // The signature's arithmetic: each value folded in turn into one number.
        struct SignatureHash
        {
            long value;
            bool started;

            public long Value => value;

            public void Add(long next)
            {
                if (!started) { value = 17; started = true; }
                value = unchecked(value * 1000003 + next);
            }

            // A node: its identity, parent and name, its own local placement exactly as stored (the chain of them is
            // its placement in the instance's space, with no world-space round trip to round them; the instance root's
            // own left out), each component on its own (a float's hash is its bits: a vector's own hash folds signs
            // away), its mesh and the mesh's revision, its materials.
            public void AddNode(Transform t, bool placement)
            {
                Add(t.GetInstanceID());
                Add(t.parent != null ? t.parent.GetInstanceID() : 0);
                Add(StringComparer.Ordinal.GetHashCode(t.name));
                if (placement)
                {
                    var p = t.localPosition; var r = t.localRotation; var sc = t.localScale;
                    Add(p.x.GetHashCode()); Add(p.y.GetHashCode()); Add(p.z.GetHashCode());
                    Add(r.x.GetHashCode()); Add(r.y.GetHashCode()); Add(r.z.GetHashCode()); Add(r.w.GetHashCode());
                    Add(sc.x.GetHashCode()); Add(sc.y.GetHashCode()); Add(sc.z.GetHashCode());
                }
                AddMesh(t.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null);
                AddMesh(t.TryGetComponent<SkinnedMeshRenderer>(out var skinned) ? skinned.sharedMesh : null);
                if (!t.TryGetComponent<Renderer>(out var renderer)) return;
                foreach (var material in renderer.sharedMaterials) Add(material != null ? material.GetInstanceID() : 0);
            }

            // A mesh and its revision (dirty count, vertex count, bounds: all cheap to read), so a second edit of a dirty mesh or one
            // the Mesh API made without marking it counts too.
            void AddMesh(Mesh mesh)
            {
                Add(mesh != null ? mesh.GetInstanceID() : 0);
                Add(mesh != null ? PivotMove.Stamp(mesh) : 0);
            }
        }

        static long FileTicks(string path)
            => !string.IsNullOrEmpty(path) && System.IO.File.Exists(path) ? System.IO.File.GetLastWriteTimeUtc(path).Ticks : 0;

        GameObject SelectedObject()
        {
            var selected = Selection.activeGameObject;
            if (selected == null && Context != null)
                selected = Context.LodGroup != null ? Context.LodGroup.gameObject : Context.StandaloneRoot;
            return selected;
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
            var selected = SelectedObject();
            var instance = PivotMove.InstanceOf(selected, out var model, out string fbxPath, out string why);
            ReadTarget(selected, instance, model, fbxPath, why);
        }

        void ReadTarget(GameObject selected, Transform instance, GameObject model, string fbxPath, string why)
        {
            stale = maybeStale = pending = false;
            UpdateHook(Settled, false);
            noTarget = why;
            hoverVertex = hoverBounds = previewHover = previewNode = -1;
            previewDragging = false;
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
            long file = FileTicks(fbxPath) * 31 + FileTicks(fbxPath + ".meta");
            if (meshReadsFor.model != model || meshReadsFor.file != file)
            {
                meshReads.Clear();
                meshReadsFor = (model, file);
            }
            target = PivotMove.Read(instance, model, fbxPath, meshReads);
            readFor = ReadSignature(instance, model, fbxPath);
            ReadHierarchy();
            if (!same) resultLine = null;
            ReadDraft();
            int picked = Picked(selected, editedPath);
            if (!same || picked != edited) pivot = Vector3.zero;
            Edit(picked);
        }

        // An object of the instance selected in the Hierarchy picks its node; otherwise the node stays.
        int Picked(GameObject selected, string editedPath)
        {
            int picked = selected != null ? target.nodes.FindIndex(n => n.shownAt == selected.transform) : -1;
            return picked >= 0 ? picked : Math.Max(0, target.nodes.FindIndex(n => n.path == editedPath));
        }

        // The read stands: only the picked node may follow the selection.
        void PickSelected(GameObject selected, string editedPath)
        {
            int picked = Picked(selected, editedPath);
            if (picked == edited) return;
            pivot = Vector3.zero;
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
            SelectSource(edited);
            PivotMove.Shape(target, edited);
            leastBox = null;
            UseBox();
            hoverVertex = hoverBounds = previewHover = previewNode = -1;
        }

        // The box points and edges a pivot snaps to: the least box when found, else the node's bounds.
        void UseBox()
        {
            if (leastBox is MeshGeometry.OrientedBounds box)
            {
                boundsPoints = PivotMove.BoxPoints(box);
                PivotMove.BoxEdges(box, boundsEdges);
            }
            else
            {
                boundsPoints = PivotMove.BoundsPoints(Bounds);
                BoxEdges(Bounds, boundsEdges);
            }
            hoverBounds = previewHover = -1;
        }

        void StartLeastBox()
        {
            int node = edited;
            var source = target;
            var read = new PivotMove.FacesRead();
            MeshGeometry.OrientedBounds found = default;
            Run(new UiJob("reStruct")
                .InSlices($"Reading the faces of '{Node.name}'", () => PivotMove.ReadingFaces(source, node, read))
                .OnWorker("Finding the least box", worker =>
                {
                    var faces = read.Combine();
                    found = MinimalBox.Of(faces.positions, faces.indices, worker.Token);
                }, stallSeconds: 0)
                .Then((outcome, error) =>
                {
                    // The selection may have moved to another model (or another node) meanwhile: the box is that target's.
                    if (target == null || !ReferenceEquals(target, source) || edited != node) return;
                    if (error != null)
                    {
                        resultState = UiState.Error;
                        resultLine = $"No least box for '{Node.name}': {error.Message}";
                        UvtLog.Error("[Pivot] " + error);
                    }
                    else if (outcome == UiJobOutcome.Done && found.axes != null)
                    {
                        leastBox = found;
                        UseBox();
                    }
                    Repaint();
                    SceneView.RepaintAll();
                }));
        }

        // The least box in words: how far it is turned from the node's axes, its size against the node's box.
        string LeastBoxWords(MeshGeometry.OrientedBounds box)
        {
            float angle = Quaternion.Angle(Quaternion.identity, MinimalBox.Rotation(box));
            var size = box.Size;
            return (MinimalBox.IsTurned(box) ? $"Turned {angle:0.##}° from the axes of '{Node.name}'" : $"Along the axes of '{Node.name}'")
                + $": {size.x:0.###} × {size.y:0.###} × {size.z:0.###} (node box {Bounds.size.x:0.###} × {Bounds.size.y:0.###} × {Bounds.size.z:0.###})";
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
            else if (maybeStale) Recheck();
            if (target == null || target.instance == null)
            {
                UiEmptyState.Draw("No model selected",
                    (noTarget != null ? noTarget + ". " : "") +
                    "Select an instance of an FBX model in a scene (the model itself, a prefab variant of it, or one nested in another prefab).");
                UiStatus.Message(resultState, resultLine);
                DrawBackup();
                return;
            }

            UiSection.Gap();
            DrawModel();
            UiSection.Gap();
            DrawHierarchy();
            UiSection.Gap();
            DrawElements();
            DrawPivot();
            UiSection.Gap();
            if (UiActions.Primary("Apply Pivot to FBX", WriteTooltip, WriteBlockedBy()))
                Later(StartWrite);
            UiStatus.Message(resultState, resultLine);
            DrawBackup();
        }

        // The files the last write changed, as they were before it: a write of the FBX and of the scenes and prefabs that use
        // it is not undone by Undo, but by putting these back (the folder's README says how).
        void DrawBackup()
        {
            string folder = FileBackup.Last;
            if (string.IsNullOrEmpty(resultLine) || string.IsNullOrEmpty(folder)) return;
            if (UiActions.Button("Show Backup", "Opens the folder that keeps every file the last write changed (the FBX and its .meta, the sidecar, " +
                "the scenes and prefabs rebound or saved), as it was just before the write. Undo cannot bring those files back; its README.txt " +
                "says how to put them back. " + folder, UiRole.Neutral, System.IO.Directory.Exists(folder) ? null : "The backup's folder is gone"))
                EditorUtility.RevealInFinder(System.IO.Path.Combine(folder, "README.txt"));
        }

        void DrawModel()
        {
            UiSection.Draw("Model", () =>
            {
                UiStatus.Note($"'{target.instance.name}' — {System.IO.Path.GetFileName(target.fbxPath)}");
                UiStatus.Note($"{target.meshes.Count} mesh(es), {target.triangles:N0} triangles, size {PivotMove.Format(target.bounds.size)}");
                foreach (string note in target.notes) UiStatus.Line(UiState.Warning, note);
                // Only the pivot move is stopped by it: the hierarchy edits, Split, Merge and Bake Scale go on.
                if (target.blockedBy != null) UiStatus.Line(UiState.Warning, "Pivot move: " + target.blockedBy);
                target.swapped.RemoveAll(f => f == null);
                if (target.swapped.Count > 0 && UiActions.Button("Use the Model's Meshes",
                        "Puts the model's own mesh back on the nodes that show a copy left in the scene (" +
                        string.Join(", ", target.swapped.Select(f => f.name)) + "), as one Undo step: Undo shows the copies again. " +
                        "The pivot move, Split, Merge, Bake Scale, Align and Take Out on those nodes need it; the hierarchy edits do not.", UiRole.Neutral))
                {
                    int changed = PivotConsumers.UseModelMeshes(target.swapped);
                    UvtLog.Info($"[reStruct] The model's own mesh put back on {changed} node(s) of '{target.instance.name}' (Undo takes it back).");
                    Later(OnRefresh);
                }
            }, "The model the pivot moves in: the FBX behind the selected instance. Every mesh of the file moves with it.");
        }

        // A change not read yet: every write takes the model's space of the last read, so each waits for the next read.
        // A node a write changes the mesh of (Split, Merge, Bake Scale, Align, Take Out) that shows a copy kept in the scene:
        // the copy would stay on it apart from the file. Use the Model's Meshes (one click, Undo) puts the model's back;
        // it is not done here, since the scene it changes would then stop the write until saved.
        string CopyBlockedBy(IEnumerable<int> nodes)
        {
            var at = new HashSet<Transform>(nodes.Where(n => n >= 0 && n < target.nodes.Count).Select(n => target.nodes[n].shownAt).Where(t => t != null));
            var copy = target.swapped.FirstOrDefault(f => f != null && at.Contains(f.transform));
            return copy != null ? $"'{copy.name}' shows a copy of its mesh kept in the scene: press Use the Model's Meshes (Model box) first" : null;
        }

        string ReadingBlockedBy => stale || maybeStale || pending ? "The model changed: reading it again" : null;

        // What stops a write of the file other than the pivot move: Prefab Mode, a skinned model, a mesh changed in
        // memory and not saved. A mesh node showing a copy (PivotTarget.swapped) does not: the hierarchy edits keep
        // the instance's override as it is, and only the pivot move would part the copy from the model.
        string EditBlockedBy => PivotMove.StageBlock() ?? target.editBlockedBy ?? PivotMove.UnsavedBlock(target);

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
                    if (leastBox == null)
                    {
                        if (UiActions.Button("Find Least Box", "Finds the box of least volume around the picked node's meshes, along their " +
                            "faces: a turned or leaning part comes out square with its own sides. Its corners, edge middles and centre " +
                            "then stand for the box points a pivot snaps to.", UiRole.Neutral, JobBlockedBy))
                            Later(StartLeastBox);
                    }
                    else
                    {
                        if (UiActions.Button("Node Box", "Back to the box along the node's own axes.", UiRole.Neutral))
                        {
                            leastBox = null;
                            UseBox();
                            Repaint();
                            SceneView.RepaintAll();
                        }
                        if (UiActions.Button("Align to Box", AlignTooltip, UiRole.Overwrite, AlignBlockedBy(false)))
                            Later(() => StartAlign(false));
                        if (UiActions.Button("Turn to Model Axes", TurnTooltip, UiRole.Overwrite, AlignBlockedBy(true)))
                            Later(() => StartAlign(true));
                    }
                    GUILayout.FlexibleSpace();
                }
                if (leastBox is MeshGeometry.OrientedBounds shownBox) UiStatus.Note(LeastBoxWords(shownBox));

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
            if (ReadingBlockedBy != null) return ReadingBlockedBy;
            if (target.blockedBy != null) return target.blockedBy;
            if (draft != null && draft.Changed) return "Apply or revert the hierarchy edits first: one change of the file at a time";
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
            // few a frame (with progress and Cancel), the FBX is edited on a worker; its save, its import and the few
            // prefabs and scene objects that follow it are one step, with nothing in between that could change the instances.
            var writing = new PivotWriting(target, pivot, edited == 0 ? null : Node.model);
            string file = writing.File;
            Run(new UiJob("reStruct")
                .InSlices("Checking the model", writing.Checking)
                .InSlices("Finding the scenes' and prefabs' instances of the model", writing.Scanning)
                // The FBX loaded and edited on a worker, the trial imports a step each; the instances follow the file in
                // the step of its save and import: nothing may change between the two.
                .InSlices($"Writing the pivot into {file} and keeping its instances in place", () => writing.Writing(sliced: true))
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

        bool Ready => Shown && !maybeStale && !pending;
        // The last read stays drawn in the 3D view while a change settles: dropping it would show the context's meshes
        // for a moment on every drag. Only taking input waits for the read to catch up (Ready).
        bool Shown => target != null && target.instance != null && !stale;

        // The instance's object of each model node, for the meshes the 3D view shows: a node hidden by its eye is left out there too.
        readonly Dictionary<Transform, GameObject> shownObjects = new Dictionary<Transform, GameObject>();
        PivotTarget shownObjectsFor;

        public bool Get3DContent(List<MeshViewport3D.Item> items)
        {
            if (!Shown) return false;
            if (shownObjectsFor != target)
            {
                shownObjectsFor = target;
                shownObjects.Clear();
                foreach (var node in target.nodes)
                    if (node.model != null && node.shownAt != null) shownObjects[node.model] = node.shownAt.gameObject;
            }
            var scene = SceneVisibilityManager.instance;
            for (int k = 0; k < target.shown.Count; k++)
            {
                var (mesh, rootFromNode, materials) = target.shown[k];
                if (mesh == null) continue;
                var source = k < target.shownSource.Count ? target.shownSource[k] : null;
                if (source != null && shownObjects.TryGetValue(source, out var go) && go != null
                    && (scene.IsHidden(go) || (Context != null && Context.OutsidePreviewLod(go.GetComponent<Renderer>())))) continue;
                if (HiddenForElements(source)) continue;
                items.Add(new MeshViewport3D.Item(mesh, rootFromNode, materials));
            }
            // The view stays the tab's even with every mesh hidden: false would bring back the context's meshes, the hidden ones among them.
            return true;
        }

        public void OnDraw3D(MeshViewport3D view)
        {
            if (!Shown) return;
            DrawElementsIn3D(view);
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
            // The pivot and the node pivots under the cursor take the click before an element behind them.
            bool onHandle = previewHover >= 0 || previewNode >= 0
                || view.TryProject(Frame.MultiplyPoint3x4(pivot), out var handle, out _) && (handle - input.mousePosition).magnitude <= SnapReach;
            if (!onHandle && ElementClick(view, input)) { Repaint(); return; }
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
                for (int i = 0; i + 1 < boundsEdges.Count; i += 2) Handles.DrawLine(boundsEdges[i], boundsEdges[i + 1]);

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
