// PivotTool.cs — the reStruct tab: what is inside a model's FBX, changed in the file.
//
// The tab works on an instance of an FBX model in a scene (the selection, else the model Mesh Lab shows; which one of an
// object made of several is chosen in the window's Target fold, PivotTool.Models.cs), and does three kinds of work, each a
// part of the tab with a button of its own (PivotTool.Part): the pivot of the model or of one of its nodes moved (this
// file), the tree's names, parents, empty nodes and deletions edited as a draft and written together (PivotTool.Tree.cs),
// and what is written at once, a mesh split, merged, straightened or scaled (PivotTool.Meshes.cs, PivotTool.Elements.cs).
// The model's tree stands over all three: the row picked there is what they work on.
//
// The pivot: the model, its current pivot, the new one and the points it can take are drawn in Mesh Lab's 3D view and in
// the Scene view, and picked there: in BBox mode a click on a point of the bounds (each axis at its minimum, centre or
// maximum: corners, middles of edges, centres of faces, the centre), in Vertex mode a click on a vertex, in every mode a
// drag of the new pivot (snapped as the mode says). The new pivot is a point in the picked node's space, as the instance
// shows its meshes. The write (PivotMove) moves the meshes' points against the node in the FBX, and the objects that show
// the model so that the meshes stay where they are in the scene.
//
// A node is picked in the tree, by a click on its pivot in either view, or by selecting its object in the Hierarchy.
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
    internal sealed partial class PivotTool : MeshLabTab, IUvToolWindowPreferences, IUvTool3D, IUvTool3DInput, IUvToolSave
    {
        public override string ToolName => "reStruct";
        public override string ToolId => "pivot";
        public override int ToolOrder => 42;

        internal enum Snap { Free, Bounds, Vertex }

        /// <summary>The tab's parts: what stands under the tree, each with its own write.</summary>
        internal enum Part { Pivot, Tree, Meshes }

        // What a line of the tab in the Console starts with.
        const string LogTag = "[reStruct] ";
        const string TreePart = "Names & Tree", MeshesPart = "Meshes", PivotPart = "Pivot";

        static readonly string[] PartNotes =
        {
            "Moves the pivot of the picked node; the mesh stays where it is in the scene.",
            "Rename, regroup, add and delete nodes. Nothing is written before Apply Names & Hierarchy.",
            "Every orange button here writes the FBX at once. Undo cannot take that back; a copy of every changed file is kept (Show Backup).",
        };

        static readonly GUIContent[] SnapOptions =
        {
            new GUIContent("Free", "Drag the new pivot anywhere; for an exact place, type how far it moves under Move by."),
            new GUIContent("BBox", "Click one of the 27 points of the box around the picked node: corners, middles of edges, centres of faces, the centre."),
            new GUIContent("Vertex", "Click a vertex of the picked node's meshes: the one nearest the cursor lights up."),
        };

        static readonly GUIContent[] BoxOptions =
        {
            new GUIContent("Own Axes", "The box along the node's own axes."),
            new GUIContent("Smallest", "The smallest box around the node's meshes at any angle: a part that leans gets a box that leans with it. Finds it first; nothing is written."),
        };

        static readonly GUIContent[] AlongOptions =
        {
            new GUIContent("Min", "The box's side with the lowest value along this axis."),
            new GUIContent("Centre", "The box's middle along this axis."),
            new GUIContent("Max", "The box's side with the highest value along this axis."),
        };

        static readonly string[] SnapHints =
        {
            "Drag the blue point in the 3D view or the Scene view.",
            "Click a yellow point of the box in the 3D view or the Scene view.",
            "Click a vertex in the 3D view or the Scene view.",
        };

        static readonly string[] AxisNames = { "X", "Y", "Z" };
        // The smallest box leans against the node: its sides are no axis of it.
        static readonly string[] SideNames = { "Side 1", "Side 2", "Side 3" };

        /// <summary>Vertex mode draws every vertex as a dot up to this many; above it only the one under the cursor.</summary>
        const int VertexDotsLimit = 20000;

        /// <summary>How near the cursor (in points of the Scene view) a point snaps.</summary>
        const float SnapReach = 14f;

        Snap snap = Snap.Bounds;
        Part part = Part.Pivot;
        // With the model's own pivot: the nodes below its root keep theirs.
        bool keepParts;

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
        Vector3[] boundsEdges = Array.Empty<Vector3>();
        // The distinct vertices of the picked node's meshes and those below it, in its space: what Vertex snaps to. Made on a
        // worker when Vertex is what a click takes, for the node pointsOf; empty until they are there. The mesh is their dots in
        // the 3D view, made once with them; none above VertexDotsLimit.
        readonly PreviewWork<(Vector3[] points, PreviewPoints.Data dots)> pointsWork = new PreviewWork<(Vector3[], PreviewPoints.Data)>("reStruct vertices");
        PivotNode pointsOf;
        Vector3[] points = Array.Empty<Vector3>();
        Mesh pointDots;
        // The picked node's box of least volume (Box: Smallest), in its space; while set, the box points and edges are its.
        MeshGeometry.OrientedBounds? leastBox;

        /// <summary>The node whose pivot is placed: an index of <see cref="PivotTarget.nodes"/>, 0 the root.</summary>
        int edited;
        /// <summary>The nodes' pivots and the lines to their parents', in the instance root's space.</summary>
        Vector3[] nodePivots = Array.Empty<Vector3>();
        // The hierarchy as edited (names, parents, new empty nodes) until Apply Names & Hierarchy, the read of the model it
        // was last matched to and the tree it was built from. Each model's edits are kept in PivotDraftStore meanwhile.
        PivotHierarchyDraft draft;
        PivotTarget draftOf;
        string draftFor;
        /// <summary>The draft node picked in the tree; the node in rename, with its text; the row a drag stands on.</summary>
        int selectedItem, renaming = -1, dropTarget = -1, dragCandidate = -1;
        // The rows picked together (Ctrl / Cmd or Shift + click), the picked one among them; the row a Shift + click counts from,
        // and the row of several that a plain click leaves alone once the button is up (a drag takes them all).
        readonly HashSet<int> picked = new HashSet<int> { 0 };
        int pickedFrom, singleOnUp = -1;
        // The row under the cursor: lit, and its eye shown, as in the Hierarchy.
        int hoverItem = -1;
        // The draft before each edit, for Undo Edit.
        readonly List<PivotHierarchyDraft.Saved> history = new List<PivotHierarchyDraft.Saved>();
        string renameText;
        bool renameFocus;
        // The field was drawn in this pass; its name is taken and it only waits for the mouse button to be let go; a name
        // typed whose edit is not made yet, and one refused since the last press of a mouse button.
        bool renameDrawn, renameTaken, nameEnded, nameRefused;
        int revealItem = -1;
        Vector2 dragFrom;
        Vector3[] nodeLinks = Array.Empty<Vector3>();
        /// <summary>Folded nodes of the tree, by draft id.</summary>
        readonly HashSet<int> folded = new HashSet<int>();
        readonly List<(int id, int depth)> treeRows = new List<(int, int)>();
        Vector2 treeScroll;

        /// <summary>The new pivot in the picked node's space: zero is where it is now.</summary>
        Vector3 pivot;

        // ── The Scene view ──
        int hoverVertex = -1;
        int hoverBounds = -1;

        // ── Mesh Lab's 3D view ──
        int previewHover = -1;   // a bounds point (BBox) or a vertex (Vertex) under the cursor
        int previewNode = -1;    // a node's pivot under the cursor
        bool previewDragging;
        bool toolsHidden;
        bool toolsWereHidden; // Tools.hidden as it was before the tab hid it

        // ── What was said last ──
        /// <summary>The box a message belongs under: the one whose button or row it answers.</summary>
        enum Place { Pivot, Tree, Meshes, Straighten, Elements }
        string resultLine;
        UiState resultState;
        Place resultAt;
        // The message was drawn in this pass; it is scrolled into view once, after a write.
        bool resultDrawn, resultReveal;
        // The model last shown: a message is dropped when another is.
        string shownPath;
        // Show Backup: the folder of the tab's last write and what that write was; kept over a recompile.
        const string BackupKey = "SashaRX.UnityMeshLab.reStruct.Backup";
        string backupFolder, backupOf;
        // The scenes that are not open which stopped the pivot write for the user's word, and per model those the user let shift.
        List<string> closedScenes;
        readonly Dictionary<string, HashSet<string>> shiftAnyway = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        // The canvas showed the UV layout when it was drawn last: the points to pick stand in its 3D view.
        bool canvasInUv, canvasDrawsUv;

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
            stale = modelsStale = true;
            ReadBackup();
            SelectionChanges(MarkStale, true);
            EditorApplication.hierarchyChanged -= MarkHierarchy;
            EditorApplication.hierarchyChanged += MarkHierarchy;
            SceneVisibilityManager.visibilityChanged -= Repaint;
            SceneVisibilityManager.visibilityChanged += Repaint;
            SceneView.RepaintAll();
        }

        // Leaving the tab gives back the Scene view's own handles and stops watching the selection.
        protected override void OnDeactivating()
        {
            SelectionChanges(MarkStale, false);
            EditorApplication.hierarchyChanged -= MarkHierarchy;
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
            // The tree's edits stay kept for the session (PivotDraftStore): the window opened again shows them.
            DropElements();
            DropPoints();
            SelectionChanges(MarkStale, false);
            EditorApplication.hierarchyChanged -= MarkHierarchy;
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
            stale = modelsStale = true;
            Repaint();
            SceneView.RepaintAll();
        }

        void MarkStale()
        {
            maybeStale = true;
            Repaint();
            SceneView.RepaintAll();
        }

        // Objects came, went or moved in the tree: the models that stand in the object are looked for again.
        void MarkHierarchy()
        {
            modelsStale = true;
            MarkStale();
        }

        // After an editor event: read again only what changed. The same instance with every node, mesh and placement
        // as read keeps its read (another object moved, the instance itself moved: its read is in its own space);
        // one that changes again and again (dragged) is read once the changes stop, never in every frame of a drag.
        void Recheck()
        {
            maybeStale = false;
            var instance = FindInstance(ModelObject(), out var model, out string fbxPath, out string why);
            // Another instance or model, or the model's file moved (its object kept): read anew.
            if (instance == null || target == null || target.instance != instance || target.model != model
                || !string.Equals(target.fbxPath, fbxPath, StringComparison.Ordinal))
            {
                ReadTarget(instance, model, fbxPath, why);
                return;
            }
            long signature = ReadSignature(instance, model, fbxPath);
            if (signature == readFor)
            {
                // As read (or changed and back again, an undone drag): nothing to read.
                pending = false;
                UpdateHook(Settled, false);
                PickSelected(Selection.activeGameObject);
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
            ReadTarget();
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

        // The object the window showed when the target was read.
        GameObject shownAtRead;

        // The object the model is found from: the selected one; with nothing selected (a click on empty space) the model stays,
        // unless the window shows another object by now.
        GameObject ModelObject()
        {
            var selected = Selection.activeGameObject;
            if (selected != null) return selected;
            var shown = Context?.ShownRoot;
            return target?.instance != null && (shown == null || shown == shownAtRead) ? target.instance.gameObject : shown;
        }

        // ── Preferences ──
        bool preferencesRestored;

        [Serializable]
        sealed class SavedSettings
        {
            public bool saved;
            public Snap snap;
            public Part part;
            public bool keepParts;
        }

        void RestorePreferences()
        {
            if (preferencesRestored) return;
            preferencesRestored = true;
            var saved = LoadPreferences<SavedSettings>();
            if (!saved.saved) return;
            snap = MeshLabWindowPreferences.ValidEnum(saved.snap, Snap.Bounds);
            part = MeshLabWindowPreferences.ValidEnum(saved.part, Part.Pivot);
            keepParts = saved.keepParts;
        }

        public void SaveWindowPreferences()
        {
            if (preferencesRestored) SavePreferences(new SavedSettings { saved = true, snap = snap, part = part, keepParts = keepParts });
        }

        // ── Reading the target ──

        void ReadTarget()
        {
            var instance = FindInstance(ModelObject(), out var model, out string fbxPath, out string why);
            ReadTarget(instance, model, fbxPath, why);
        }

        void ReadTarget(Transform instance, GameObject model, string fbxPath, string why)
        {
            stale = maybeStale = pending = false;
            shownAtRead = Context?.ShownRoot;
            UpdateHook(Settled, false);
            noTarget = why;
            hoverVertex = hoverBounds = previewHover = previewNode = -1;
            previewDragging = false;
            if (instance == null)
            {
                target = null;
                boundsPoints = boundsEdges = nodePivots = nodeLinks = Array.Empty<Vector3>();
                return;
            }
            // The same model again (after a write, a refresh) keeps the node and the point being placed; another starts at its root's pivot.
            bool same = target != null && target.instance == instance && target.model == model;
            string editedPath = same && edited < target.nodes.Count ? target.nodes[edited].path : "";
            var editedAt = same && edited < target.nodes.Count ? target.nodes[edited].shownAt : null;
            // A message about a write stays while its model is shown: a write may open its scene again, which makes the instance a new one.
            if (shownPath != null && !string.Equals(shownPath, fbxPath, StringComparison.Ordinal)) { resultLine = null; closedScenes = null; }
            shownPath = fbxPath;
            long file = FileTicks(fbxPath) * 31 + FileTicks(fbxPath + ".meta");
            if (meshReadsFor.model != model || meshReadsFor.file != file)
            {
                meshReads.Clear();
                meshReadsFor = (model, file);
            }
            target = PivotMove.Read(instance, model, fbxPath, meshReads);
            readFor = ReadSignature(instance, model, fbxPath);
            ReadHierarchy();
            ReadDraft();
            int node = NodeOf(Selection.activeGameObject, editedPath, editedAt);
            // The point placed goes with its node, the same object wherever it stands in the list now (a node added or moved before
            // it shifts that place): another one starts at its own pivot.
            bool stays = same && IsStill(target, node, edited, editedAt);
            if (!stays) { pivot = Vector3.zero; closedScenes = null; }
            if (placedAtWrite != null)
            {
                // The write of the tree opened the model's scene again: the point went with the old object, which its result says.
                if (!stays && resultAt == Place.Tree && resultLine != null && string.Equals(placedAtWrite, fbxPath, StringComparison.Ordinal))
                    resultLine += PivotDropped;
                placedAtWrite = null;
            }
            // A new empty row stays picked: it has no node of the model that a read could pick instead.
            bool rowStays = same && node == edited && PickedRow != null && PivotHierarchyDraft.IsNew(PickedRow);
            Edit(node, rowStays);
        }

        /// <summary>
        /// Whether <paramref name="node"/> of the read is the one that stood at the index <paramref name="was"/> with the
        /// object <paramref name="at"/> before it: by the object; by the index for a node the instance has no object of.
        /// </summary>
        internal static bool IsStill(PivotTarget target, int node, int was, Transform at)
            => at != null ? target.nodes[node].shownAt == at : node == was && target.nodes[node].shownAt == null;

        // An object of the instance selected in the Hierarchy picks its node; otherwise the node stays: the same object, where
        // it still is one, whatever its name and place in the tree are now.
        int NodeOf(GameObject selected, string editedPath, Transform editedAt)
        {
            int node = NodeOf(selected);
            if (node < 0 && editedAt != null) node = target.nodes.FindIndex(n => n.shownAt == editedAt);
            return node >= 0 ? node : Math.Max(0, target.nodes.FindIndex(n => n.path == editedPath));
        }

        // The node an object of the instance stands for; -1 for an object that is none of its, and for none.
        int NodeOf(GameObject selected) => selected != null ? target.nodes.FindIndex(n => n.shownAt == selected.transform) : -1;

        // The model whose tree was written while a new pivot was placed on it, until the read after the write; and what is said
        // where the point could not be kept.
        string placedAtWrite;
        const string PivotDropped = "; the new pivot placed before it was not written: place it again";

        // The read stands: only the picked node may follow the selection. Where the selection names no node (nothing is
        // selected) it stays, with the pivot placed on it.
        void PickSelected(GameObject selected)
        {
            int node = NodeOf(selected);
            if (node < 0 || node == edited) return;
            pivot = Vector3.zero;
            closedScenes = null;
            Edit(node);
        }

        void ReadHierarchy()
        {
            nodePivots = new Vector3[target.nodes.Count];
            var links = new List<Vector3>(2 * target.nodes.Count);
            for (int i = 0; i < target.nodes.Count; i++)
            {
                nodePivots[i] = target.nodes[i].shown.MultiplyPoint3x4(Vector3.zero);
                if (target.nodes[i].parent < 0) continue;
                links.Add(nodePivots[target.nodes[i].parent]);
                links.Add(nodePivots[i]);
            }
            nodeLinks = links.ToArray();
        }

        // The node whose pivot is placed from now on: its meshes and those below it are what the tab snaps to.
        void Edit(int index, bool rowStays = false)
        {
            edited = Mathf.Clamp(index, 0, target.nodes.Count - 1);
            if (!rowStays) SelectSource(edited);
            PivotMove.Shape(target, edited);
            leastBox = null;
            UseBox();
            hoverVertex = hoverBounds = previewHover = previewNode = -1;
        }

        // The box points and edges a pivot snaps to: the least box when found, else the node's bounds.
        void UseBox()
        {
            ForgetStandsThere();
            var box = Box;
            boundsPoints = PivotMove.BoxPoints(box);
            boundsEdges = PivotMove.BoxEdges(box);
            hoverBounds = previewHover = -1;
        }

        // The picked node's vertices asked for, once, where Vertex is what a click takes. A node picked again after another one, or
        // read anew with its model, has them made again.
        void AskPoints()
        {
            if (snap != Snap.Vertex || !PlacesPivot || ReferenceEquals(pointsOf, Node)) return;
            DropPoints();
            pointsOf = Node;
            var meshes = PivotMove.PlacedVertices(target, edited);
            pointsWork.Enqueue(() => token =>
            {
                var distinct = PivotMove.DistinctPoints(meshes, token);
                return (distinct, distinct.Length <= VertexDotsLimit ? PreviewPoints.Build(distinct, token) : null);
            }, made =>
            {
                points = made.points;
                pointDots = made.dots?.Upload();
                Repaint();
                SceneView.RepaintAll();
            });
        }

        void DropPoints()
        {
            pointsWork.Dispose();
            pointsOf = null;
            points = Array.Empty<Vector3>();
            if (pointDots != null) UnityEngine.Object.DestroyImmediate(pointDots);
            pointDots = null;
        }

        void StartLeastBox(Place at)
        {
            int node = edited;
            var source = target;
            var read = new PivotMove.FacesRead();
            MeshGeometry.OrientedBounds found = default;
            Run(new UiJob("reStruct")
                .InSlices($"Reading the faces of '{Node.name}'", () => PivotMove.ReadingFaces(source, node, read))
                .OnWorker("Finding the smallest box", worker =>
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
                        Say(at, UiState.Error, $"No smallest box for '{Node.name}': {error.Message}");
                        UvtLog.Error("[Pivot] " + error);
                    }
                    else if (outcome == UiJobOutcome.Done && found.axes != null)
                    {
                        leastBox = found;
                        UseBox();
                    }
                    else if (outcome == UiJobOutcome.Done) Say(at, UiState.NotRun, $"'{Node.name}' has no mesh to put a box around");
                    Repaint();
                    SceneView.RepaintAll();
                }));
        }

        void DropLeastBox()
        {
            leastBox = null;
            UseBox();
            Repaint();
            SceneView.RepaintAll();
        }

        // The least box in words: how far it is turned from the node's axes, its size against the node's box.
        string LeastBoxWords(MeshGeometry.OrientedBounds box)
        {
            float angle = Quaternion.Angle(Quaternion.identity, MinimalBox.Rotation(box));
            // Each side in metres, whatever way it lies in the node.
            var placed = InScene;
            var size = new Vector3(placed.MultiplyVector(box.axes[0] * box.Size.x).magnitude,
                placed.MultiplyVector(box.axes[1] * box.Size.y).magnitude, placed.MultiplyVector(box.axes[2] * box.Size.z).magnitude);
            return (MinimalBox.IsTurned(box) ? $"It leans {UiNumber.Of(angle, "0.##")}° from the axes of '{Node.name}'" : $"It stands along the axes of '{Node.name}'")
                + $": {PivotMove.Metres(size)} (the box along its axes: {PivotMove.Metres(PivotMove.ToMetres(Bounds.size, MetresPerUnit))})";
        }

        PivotNode Node => target.nodes[edited];

        /// <summary>From the picked node's space to the instance root's.</summary>
        Matrix4x4 Frame => Node.shown;

        /// <summary>The picked node's meshes and those below it, in its space.</summary>
        Bounds Bounds => Node.bounds;

        Vector3[] Points => ReferenceEquals(pointsOf, Node) ? points : Array.Empty<Vector3>();

        /// <summary>From the picked node's space to the scene.</summary>
        Matrix4x4 InScene => target.instance.localToWorldMatrix * Frame;

        Vector3 MetresPerUnit => PivotMove.MetresPerUnit(InScene);

        /// <summary>The box shown: the smallest one when it was found, else the one along the node's axes.</summary>
        MeshGeometry.OrientedBounds Box => leastBox ?? PivotMove.AlongAxes(Bounds);

        /// <summary>A new pivot is placed and not written.</summary>
        bool Placed => target != null && !PivotMove.IsNoMove(pivot, Bounds);

        // The picked row of the tree; null before the tree is read.
        PivotHierarchyDraft.Item PickedRow => draft != null && selectedItem >= 0 && selectedItem < draft.Items.Count ? draft.Items[selectedItem] : null;

        /// <summary>Whether the pivot is being placed: the part is shown, and its row is a node of the model.</summary>
        bool PlacesPivot => part == Part.Pivot && (PickedRow == null || !PivotHierarchyDraft.IsNew(PickedRow));

        // A node picked in the list or in a view: the Hierarchy selects its object, which the tab reads back.
        void PickNode(int index)
        {
            if (target == null || index == edited || index < 0 || index >= target.nodes.Count) return;
            pivot = Vector3.zero;
            closedScenes = null;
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
            resultDrawn = renameDrawn = false;
            DrawLooked();
            if (target == null || target.instance == null)
            {
                DrawEmpty();
                DrawWaiting(null);
                DrawResult();
                return;
            }

            ReadDraft();
            AskPoints();
            UiSection.Gap();
            DrawParts();
            DrawWaiting(target.fbxPath);
            UiSection.Gap();
            DrawModel();
            PressedAnywhere();
            UiSection.Gap();
            switch (part)
            {
                case Part.Tree: DrawTreePart(); break;
                case Part.Meshes: DrawMeshesPart(); break;
                default: DrawPivotPart(); break;
            }
            // What was said for a part not shown now (its write ended after the user went on) is said here all the same.
            DrawResult();
        }

        // The three parts, each naming what waits in it.
        void DrawParts()
        {
            int edits = draft.ChangeCount;
            var options = new[]
            {
                new GUIContent(Placed ? PivotPart + " (placed)" : PivotPart, PartNotes[(int)Part.Pivot] + (Placed ? "\n\nA new pivot is placed and not written yet." : "")),
                new GUIContent(edits > 0 ? $"{TreePart} ({edits})" : TreePart, PartNotes[(int)Part.Tree] + (edits > 0 ? $"\n\n{Edits(edits)} {(edits == 1 ? "is" : "are")} not written yet." : "")),
                new GUIContent(MeshesPart, "Split a mesh, merge meshes, bake a scale, straighten a part, take pieces out. " + PartNotes[(int)Part.Meshes]),
            };
            using (new EditorGUILayout.HorizontalScope())
            {
                int chosen = UiActions.Segments((int)part, options);
                if (chosen != (int)part) ShowPart((Part)chosen);
                GUILayout.FlexibleSpace();
            }
            UiStatus.Note(PartNotes[(int)part]);
        }

        static string Edits(int count) => MeshValidation.Plural(count, "edit", "edits");

        void ShowPart(Part next)
        {
            if (part == next) return;
            part = next;
            ForgetStandsThere();
            hoverVertex = hoverBounds = previewHover = -1;
            Repaint();
            SceneView.RepaintAll();
        }

        // ── What was said last, and the way back ──

        // Says what a button or a row's edit came to, in the box it was pressed in. reveal: a write is over, its words are
        // brought into view.
        void Say(Place at, UiState state, string line, bool reveal = false)
        {
            resultAt = at;
            resultState = state;
            resultLine = line;
            resultReveal = reveal;
            Repaint();
        }

        void DrawResult(Place at)
        {
            if (resultAt == at) DrawResult();
        }

        void DrawResult()
        {
            if (resultDrawn) return;
            resultDrawn = true;
            UiStatus.Message(resultState, resultLine);
            if (!string.IsNullOrEmpty(resultLine) && resultReveal && Event.current.type == EventType.Repaint)
            {
                resultReveal = false;
                GUI.ScrollTo(GUILayoutUtility.GetLastRect());
                Repaint();
            }
            if (resultAt == Place.Pivot) DrawClosedScenes();
            DrawBackup();
        }

        // The files the last write changed, as they were before it: a write of the FBX and of the scenes and prefabs that use
        // it is not undone by Undo, but by putting these back (the folder's README says how). There until the next write.
        void DrawBackup()
        {
            if (string.IsNullOrEmpty(backupFolder)) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Show Backup", "Opens the folder with every file the last write changed (the FBX and its .meta, scenes, " +
                    "prefabs), as it was just before that write. Undo cannot bring those files back; README.txt in the folder " +
                    "says how to put them back.\n\n" + backupFolder, UiRole.Neutral,
                    System.IO.Directory.Exists(backupFolder) ? null : "The backup's folder is gone"))
                    EditorUtility.RevealInFinder(System.IO.Path.Combine(backupFolder, "README.txt"));
                UiStatus.Note("The files before: " + backupOf);
            }
        }

        // A write that kept files: its folder is the way back from now on; one that wrote nothing leaves the one before it.
        void TookBackup(string folder, string of)
        {
            if (string.IsNullOrEmpty(folder)) return;
            backupFolder = folder;
            backupOf = of;
            SessionState.SetString(BackupKey, folder + "\n" + of);
        }

        void ReadBackup()
        {
            if (backupFolder != null) return;
            var kept = SessionState.GetString(BackupKey, "").Split('\n');
            if (kept.Length != 2 || !System.IO.Directory.Exists(kept[0])) return;
            backupFolder = kept[0];
            backupOf = kept[1];
        }

        // ── The model and its tree ──

        void DrawModel()
        {
            UiSection.Draw("Model: " + System.IO.Path.GetFileName(target.fbxPath), () =>
            {
                UiStatus.Note($"'{target.instance.name}': {MeshValidation.Plural(target.meshes.Count, "mesh", "meshes")}, {UiNumber.Count(target.triangles)} triangles, " +
                    PivotMove.Metres(PivotMove.ToMetres(target.bounds.size, PivotMove.MetresPerUnit(target.instance.localToWorldMatrix))));
                target.swapped.RemoveAll(f => f == null);
                if (target.swapped.Count > 0)
                {
                    UiStatus.Line(UiState.Warning, target.swapped.Count == 1
                        ? $"'{target.swapped[0].name}' shows a copy of its mesh kept in the scene, not the FBX's mesh"
                        : $"{target.swapped.Count} nodes show copies of their meshes kept in the scene, not the FBX's meshes");
                    if (UiActions.Button("Use the Model's Meshes",
                        "Puts the FBX's own mesh back on the nodes that show a copy left in the scene (" +
                        string.Join(", ", target.swapped.Select(f => f.name)) + "), as one Undo step. " +
                        "Moving the pivot and the buttons of Meshes need it on the nodes they change; Names & Tree does not.", UiRole.Neutral))
                    {
                        int changed = PivotConsumers.UseModelMeshes(target.swapped);
                        Say(PlaceOfPart, UiState.Ok, $"{(changed == 1 ? "1 node shows" : changed + " nodes show")} the FBX's own mesh again (Undo shows the copies)");
                        UvtLog.Info($"[reStruct] The model's own mesh put back on {changed} node(s) of '{target.instance.name}' (Undo takes it back).");
                        Later(OnRefresh);
                    }
                }
                DrawTree();
            }, "The FBX behind the object selected in the scene, and what is in it. A change goes into the file, so every copy of the model changes.\n\n" + TreeTooltip,
            ModelFold);
        }

        const string ModelFold = "reStruct.Model";

        // Where a word about the model itself stands: under the first box of the part shown.
        Place PlaceOfPart => part == Part.Pivot ? Place.Pivot : part == Part.Tree ? Place.Tree : Place.Meshes;

        // ── What the save buttons at the foot of the sidebar are for here ──

        string IUvToolSave.SaveNote
        {
            get
            {
                const string note = "Saves what other tabs changed in this model's meshes. The pivot and the tree are written by their own buttons above.";
                int edits = draft != null && target != null ? draft.ChangeCount : 0;
                if (!Placed && edits == 0) return note;
                return note + " Not written yet: " + string.Join(", ", new[] { Placed ? "a new pivot" : null, edits > 0 ? $"{Edits(edits)} of the tree" : null }
                    .Where(w => w != null)) + ".";
            }
        }

        string IUvToolSave.SaveBlockedBy => null;

        // A change not read yet: every write takes the model's space of the last read, so each waits for the next read.
        // A node a write changes the mesh of (Split, Merge, Bake Scale, Align, Take Out) that shows a copy kept in the scene:
        // the copy would stay on it apart from the file. Use the Model's Meshes (one click, Undo) puts the model's back;
        // it is not done here, since the scene it changes would then stop the write until saved.
        string CopyBlockedBy(IEnumerable<int> nodes)
        {
            var at = new HashSet<Transform>(nodes.Where(n => n >= 0 && n < target.nodes.Count).Select(n => target.nodes[n].shownAt).Where(t => t != null));
            var copy = target.swapped.FirstOrDefault(f => f != null && at.Contains(f.transform));
            return copy != null ? $"'{copy.name}' shows a copy of its mesh kept in the scene: press Use the Model's Meshes (over the tree) first" : null;
        }

        string ReadingBlockedBy => stale || maybeStale || pending ? "The model changed: reading it again" : null;

        // What stops a write of the file other than the pivot move: Prefab Mode, a skinned model, a mesh changed in
        // memory and not saved. A mesh node showing a copy (PivotTarget.swapped) does not: the hierarchy edits keep
        // the instance's override as it is, and only the pivot move would part the copy from the model.
        string EditBlockedBy => PivotMove.StageBlock() ?? target.editBlockedBy ?? PivotMove.UnsavedBlock(target);

        // ── The pivot ──

        // A node's name on a button or a title, cut where it would push the rest out of the sidebar.
        static string Short(string name, int most = 26) => name.Length <= most ? name : name.Substring(0, most - 1) + "…";

        // What the pivot belongs to, as the title says it.
        string Whose => edited == 0 ? "the whole model" : $"'{Short(Node.name)}'";

        void DrawPivotPart()
        {
            if (PickedRow != null && PivotHierarchyDraft.IsNew(PickedRow))
            {
                UiStatus.Message(UiState.NotRun, $"'{PickedRow.name}' is a new empty node, not in the FBX yet: write it first ({TreePart}), then place its pivot. " +
                    "To move another pivot, click its row.");
                DrawResult(Place.Pivot);
                return;
            }
            UiSection.Draw("New pivot: " + Whose, DrawPivotFields,
                "The point the picked node's pivot moves to: click it in the 3D view or the Scene view, or type how far it moves. Click another row of the tree to move another pivot.",
                "reStruct.Pivot");
            UiSection.Gap();
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (!PivotClosedScenes.CanLook)
                UiStatus.Line(UiState.Warning, "Scenes that are not open are not looked for: this project does not save them as text. A copy of the model placed in one will be shifted by the move",
                    "To have them looked for, choose Force Text in Project Settings > Editor > Asset Serialization. Or open the scenes that hold the model beside this one before you move the pivot.");
#endif
            if (UiActions.Primary(edited == 0 ? "Move Pivot of the Model in FBX" : $"Move Pivot of '{Short(Node.name)}' in FBX", WriteTooltip, WriteBlockedBy(),
                    landmark: "Move Pivot of the Model in FBX"))
                Later(() => StartWrite());
            DrawResult(Place.Pivot);
        }

        void DrawPivotFields()
        {
            if (edited == 0 && target.nodes.Count > 1)
                keepParts = UiFields.Check("Parts keep their pivots", "On: only the model's own pivot moves. A door in it still turns on its hinge afterwards. " +
                    "Off: the pivots of the parts and the empty nodes move by the same distance as the model's. " +
                    "The meshes stay where they are either way. A collision node (_COL) right under the model goes with the model.", keepParts);
            // Whose pivot stays and whose goes along, before anything is placed.
            string also = edited == 0
                ? PivotMove.MovesAlong(target.nodes.Skip(1).Count(n => n.hasMesh), target.nodes.Skip(1).Count(n => !n.hasMesh), keepParts)
                : OtherLevels(target.nodes, edited);
            if (also != null) UiStatus.Note((edited == 0 ? "The meshes stay where they are. " : "") + also);
            if (canvasInUv)
                DrawShow3D("The canvas shows the UV layout: the points to click are on the model.");
            using (new EditorGUILayout.HorizontalScope())
            {
                UiFields.Label("Place by", "What a click or a drag in the 3D view and the Scene view places the new pivot at.");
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
            UiStatus.Note(snap == Snap.Vertex && pointsWork.IsPending ? "Reading the vertices of the picked node's meshes." : SnapHints[(int)snap]);
            using (new EditorGUILayout.HorizontalScope())
            {
                UiFields.Label("Box", "The box whose points a click takes, and that Bottom Centre, Box Centre and Along the box's sides go by.");
                int pressed = UiActions.SegmentPressed(leastBox == null ? 0 : 1, BoxOptions, new[] { null, leastBox == null ? JobBlockedBy : null });
                if (pressed == 0 && leastBox != null) DropLeastBox();
                else if (pressed == 1 && leastBox == null) Later(() => StartLeastBox(Place.Pivot));
                GUILayout.FlexibleSpace();
            }
            if (leastBox is MeshGeometry.OrientedBounds shownBox) UiStatus.Note(LeastBoxWords(shownBox));

            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Swatch(PivotPalette.Current, "Now", $"Where the pivot of '{Node.name}' is now.", true);
                UiStatus.Swatch(PivotPalette.Pending, "New", "Where the pivot moves to.", true);
                if (snap != Snap.Free) UiStatus.Swatch(snap == Snap.Vertex ? PivotPalette.Vertex : PivotPalette.BoundsPoint,
                    snap == Snap.Vertex ? "Vertices" : "Box points", "What a click takes.", true);
                UiStatus.Swatch(PivotPalette.Node, "Other pivots", "The pivots of the model's other nodes, each joined to its parent's: click one to pick that node.", true);
                GUILayout.FlexibleSpace();
            }
            var metres = PivotMove.ToMetres(pivot, MetresPerUnit);
            var typed = UiFields.Vector("Move by (m)", $"How far the pivot moves, in metres of the scene along the axes of '{Node.name}'. Zero leaves it where it is.", metres);
            if (typed != metres) SetPivot(PivotMove.FromMetres(typed, MetresPerUnit));

            using (new EditorGUILayout.HorizontalScope())
            {
                int bottom = BottomSide;
                if (UiActions.Button("Bottom Centre", "The middle of the box's side that faces the floor, where a prop stands on the ground: " +
                    (leastBox == null ? $"its {(bottom % 2 == 0 ? "lowest" : "highest")} {AxisNames[bottom / 2]} here." : "of the smallest box here.") +
                    " For an object that leans in the scene, the side that is down in the model's own file."))
                    PressPlace(PivotMove.SideCentre(Box, bottom));
                if (UiActions.Button("Box Centre", "The middle of the box."))
                    PressPlace(leastBox == null ? Bounds.center : Box.Point((Box.min + Box.max) * .5f));
                if (UiActions.Button("Reset", "Back to where the pivot is now.", UiRole.Neutral, Placed ? null : "The new pivot is the current one"))
                    SetPivot(Vector3.zero);
            }

            if (UiSection.Fold("Pivot.Axes", "Along the box's sides", false, leastBox == null ? "min, centre or max of X, Y, Z" : "min, centre or max of each side"))
                for (int axis = 0; axis < 3; axis++) DrawAlong(axis);
        }

        int BottomSide => PivotMove.BottomSide(Box, InScene, target.model.transform.localToWorldMatrix * Frame);

        /// <summary>
        /// That a level's pivot is moved alone: its part's other LOD levels, the nodes beside it named as it is, keep theirs.
        /// Null for a node that is no level of several.
        /// </summary>
        internal static string OtherLevels(IReadOnlyList<PivotNode> nodes, int index)
        {
            var node = nodes[index];
            if (!MeshNaming.TryParseLodSuffix(node.name, out string part, out int level)) return null;
            var others = new List<int>();
            for (int i = 0; i < nodes.Count; i++)
                if (i != index && nodes[i].parent == node.parent && MeshNaming.TryParseLodSuffix(nodes[i].name, out string otherPart, out int other)
                    && other != level && string.Equals(otherPart, part, StringComparison.OrdinalIgnoreCase) && !others.Contains(other)) others.Add(other);
            if (others.Count == 0) return null;
            others.Sort();
            return $"Only this level: {string.Join(", ", others.Select(o => "LOD" + o))} of '{part}' keep{(others.Count == 1 ? "s its pivot" : " their pivots")}.";
        }

        // One axis of the box shown: its minimum, centre or maximum, the pressed one where the pivot stands.
        void DrawAlong(int axis)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                string name = leastBox == null ? AxisNames[axis] : SideNames[axis];
                UiFields.Label(name, $"Puts the pivot at the box's minimum, centre or maximum along {name}; along the other two it stays.");
                // The point against the box: in the node's own space for the box along its axes.
                var sides = leastBox == null ? Bounds : default;
                var at = pivot;
                if (leastBox is MeshGeometry.OrientedBounds box)
                {
                    sides.SetMinMax(box.min, box.max);
                    for (int side = 0; side < 3; side++) at[side] = Vector3.Dot(pivot - box.origin, box.axes[side]);
                }
                int pressed = UiActions.SegmentPressed(PivotMove.AtAlong(sides, axis, at[axis]), AlongOptions);
                if (pressed >= 0)
                {
                    at[axis] = PivotMove.Along(sides, axis, pressed);
                    SetPivot(leastBox is MeshGeometry.OrientedBounds turned ? turned.Point(at) : at);
                }
                GUILayout.FlexibleSpace();
            }
        }

        const string WriteTooltip =
            "Writes the new pivot into the FBX. The mesh does not move in the open scenes and in prefabs: every object that shows the model is set " +
            "back in place. A part's children stay where they are too. Scenes that are not open cannot be set right: they are looked for first, " +
            "and you are asked.\n\nPrefabs are saved; the open scenes are changed and left for you to save. Undo does not take the file back: " +
            "every file changed is kept as it was (Show Backup).";

        string WriteBlockedBy()
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (JobBlockedBy != null) return JobBlockedBy;
            if (ReadingBlockedBy != null) return ReadingBlockedBy;
            if (target.blockedBy != null) return target.blockedBy;
            if (!Placed) return "Place the new pivot first: click a point in the 3D view or the Scene view, or press Bottom Centre or Box Centre";
            return null;
#else
            return NoExporter;
#endif
        }

#if !LIGHTMAP_UV_TOOL_FBX_EXPORTER
        const string NoExporter = "Writing into an FBX needs the package FBX Exporter (com.unity.formats.fbx): install it in the Package Manager";
#endif

        void SetPivot(Vector3 value)
        {
            if (value == pivot) return;
            pivot = value;
            closedScenes = null;
            if (resultAt == Place.Pivot) resultLine = null;
            Repaint();
            SceneView.RepaintAll();
        }

        // A button that names a place. The pivot of most props stands at their bottom centre already: nothing moves then, and
        // without a word the button would look broken.
        void PressPlace(Vector3 at)
        {
            SetPivot(at);
            if (!Placed) Say(Place.Pivot, UiState.NotRun, StandsThere);
        }

        const string StandsThere = "The pivot stands there already.";

        // It answers one press: of another node, another box or another part it would be untrue.
        void ForgetStandsThere()
        {
            if (resultLine == StandsThere) resultLine = null;
        }

        // The scenes the write waits for the user's word about: each shown in the Project window on a press, to be opened
        // beside this one there, or left with its copies shifted.
        void DrawClosedScenes()
        {
            if (closedScenes == null || target == null) return;
            foreach (string scene in closedScenes.Take(ClosedScenesListed))
                using (UiList.Row())
                {
                    GUILayout.Label(UiContent.Temp(PivotClosedScenes.NameOf(scene), scene), EditorStyles.label);
                    if (UiActions.Row("Show", $"Shows '{scene}' in the Project window. Drag it from there into the Hierarchy to open it beside this scene.", UiTheme.RowButtonWidth))
                        EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(scene));
                }
            if (closedScenes.Count > ClosedScenesListed) UiStatus.Note($"and {closedScenes.Count - ClosedScenesListed} more");
            UiStatus.Note("To open one beside this scene, press Show and drag it into the Hierarchy. Then press Move Pivot again.");
            if (UiActions.Button("Move Pivot Anyway", "Writes the pivot now. In the scenes listed the model's copies, or what was added to them, are shifted by the move until you set them right by hand; " +
                "you are not asked about these scenes again for this model.", UiRole.Danger, WriteBlockedBy()))
            {
                var goOn = closedScenes;
                Later(() => StartWrite(goOn));
            }
        }

        const int ClosedScenesListed = 8;

        // ── The write ──

        // goOn: the scenes that are not open whose copies of the model the user lets shift.
        void StartWrite(IReadOnlyList<string> goOn = null)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (target == null || WriteBlockedBy() != null) return;
            string modelPath = target.fbxPath;
            if (!shiftAnyway.TryGetValue(modelPath, out var allowed)) shiftAnyway[modelPath] = allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (goOn != null) allowed.UnionWith(goOn);
            // In steps, so the editor never waits on all of it: the scenes and the project's prefabs are read a
            // few a frame (with progress and Cancel), the FBX is edited on a worker; its save, its import and the few
            // prefabs and scene objects that follow it are one step, with nothing in between that could change the instances.
            var node = edited == 0 ? null : Node.model;
            var writing = new PivotWriting(target, pivot, node, keepParts) { ClosedUnread = !PivotClosedScenes.CanLook };
            var closed = PivotClosedScenes.For(target.model, modelPath, PivotWriting.Moving(target.model, node, keepParts));
            string file = writing.File, whose = edited == 0 ? "the model's pivot" : $"the pivot of '{Node.name}'";
            closedScenes = null;
            Run(new UiJob("reStruct")
                .InSlices("Checking the model", writing.Checking)
                .OnWorker("Looking for scenes that are not open and place the model", worker =>
                {
                    if (writing.Over || closed == null) return;
                    closed.Find((share, words) => worker.Report(share, words), worker.Token);
                    writing.Closed(closed.Found, closed.Found.All(allowed.Contains));
                })
                .InSlices("Finding the scenes' and prefabs' instances of the model", writing.Scanning)
                .OnWorker("Keeping the files as they are now", worker => writing.KeepFiles(worker.Token))
                // The FBX loaded and edited on a worker, the trial imports a step each; the instances follow the file in
                // the step of its save and import: nothing may change between the two.
                .InSlices($"Writing the pivot into {file} and keeping its instances in place", writing.Writing)
                .Then((outcome, error) => TookPivot(writing, error, whose, modelPath)));
#endif
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        void TookPivot(PivotWriting writing, Exception error, string whose, string modelPath)
        {
            // Another model may be shown by now: the point placed on it is its own.
            bool shown = target != null && target.fbxPath == modelPath;
            bool committed = writing.Committed;
            // Cancelled once the file is written: its instances still follow it, at once.
            if (committed && error == null && !writing.Over) writing.FinishApplying();
            if (error == null) Say(Place.Pivot, writing.Over ? writing.State : UiState.NotRun, writing.Line ?? "Cancelled before the write: nothing changed", true);
            else
            {
                Say(Place.Pivot, UiState.Error, committed
                    ? $"'{writing.File}' holds the moved pivot, but what followed failed: {error.Message}. Do not move it again"
                    : $"'{writing.File}' was not written: {error.Message}", true);
                UvtLog.Error("[Pivot] " + error);
            }
            closedScenes = shown ? writing.Waits?.ToList() : null;
            writing.Dispose();
            TookBackup(writing.BackupFolder, $"{whose} moved in '{writing.File}'");
            // Once the file is replaced the pivot is where it was asked to go: a second write would move it again.
            if (committed && shown) pivot = Vector3.zero;
            if (committed) Context?.RefreshShown();
            stale = true;
            Repaint();
            SceneView.RepaintAll();
        }
#endif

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

        // The UV layout is drawn: nothing the tab draws in 3D is to be seen, which its boxes say.
        public override void OnDrawCanvasOverlay(UvCanvasView canvas, float cx, float cy, float sz) => CanvasShows(true);

        // The tab's next click is on the model, and the canvas shows the UV layout: the line turns it.
        void DrawShow3D(string words)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Line(UiState.Warning, words);
                if (UiActions.Row("Show 3D", "Turns the canvas to the 3D view, as its switch UV | 3D does.", UiTheme.RowButtonWidth)) Context.ShowModelIn3D?.Invoke();
            }
        }

        void CanvasShows(bool uv)
        {
            if (canvasDrawsUv == uv) return;
            canvasDrawsUv = uv;
            // Not in the pass that found it: the sidebar's boxes, laid out before it, would hold a line more or less.
            Later(() =>
            {
                canvasInUv = canvasDrawsUv;
                Repaint();
            });
        }

        public void OnDraw3D(MeshViewport3D view)
        {
            CanvasShows(false);
            if (!Shown) return;
            DrawPickedIn3D(view);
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

                if (DrawsBox) view.DrawLines(boundsEdges, frame, PivotPalette.Bounds, 1.5f);
                view.DrawLines(Cross(Vector3.zero, size * .06f), frame, PivotPalette.Current, 2f);
                view.DrawPoints(new[] { Vector3.zero }, frame, PivotPalette.Current, 10f);
                if (!PlacesPivot) return;
                if (snap == Snap.Bounds)
                {
                    view.DrawPoints(boundsPoints, frame, PivotPalette.BoundsPoint, 9f);
                    if (previewHover >= 0 && previewHover < boundsPoints.Length)
                        view.DrawPoints(new[] { boundsPoints[previewHover] }, frame, PivotPalette.Hover, 16f);
                }
                else if (snap == Snap.Vertex)
                {
                    if (Points.Length > 0) view.DrawPointMesh(pointDots, frame, PivotPalette.Vertex, 4f * EditorGUIUtility.pixelsPerPoint, true);
                    if (previewHover >= 0 && previewHover < Points.Length)
                        view.DrawPoints(new[] { Points[previewHover] }, frame, PivotPalette.Hover, 14f);
                }
                if (Placed)
                {
                    view.DrawLines(new[] { Vector3.zero, pivot }, frame, PivotPalette.Pending, 1.5f);
                    view.DrawLines(Cross(pivot, size * .1f), frame, PivotPalette.Pending, 3f);
                }
                // The new pivot's point only where there is a new pivot, or where it is what the user drags: over the present
                // one it would say that one is placed.
                if (Placed || snap == Snap.Free || previewDragging)
                    view.DrawPoints(new[] { pivot }, frame, previewDragging ? PivotPalette.Hover : PivotPalette.Pending, 16f);
            }
            finally { view.XRay = xray; }
        }

        // The box is drawn while a pivot is placed on it, and in Meshes once the smallest one was found: how far the part leans.
        bool DrawsBox => PlacesPivot || (part == Part.Meshes && leastBox != null);

        // Hover lights the point a click takes; a click takes it; the new pivot drags (snapped as the
        // mode says). Clicks elsewhere are the viewport's (orbit, selection).
        void IUvTool3DInput.On3DInput(MeshViewport3D view, Event input)
        {
            if (!Ready || input.alt) return;
            // The pivot and the node pivots under the cursor take the click before an element behind them.
            bool onHandle = previewHover >= 0 || previewNode >= 0
                || PlacesPivot && view.TryProject(Frame.MultiplyPoint3x4(pivot), out var handle, out _) && (handle - input.mousePosition).magnitude <= SnapReach;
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
                    if (PlacesPivot && view.TryProject(Frame.MultiplyPoint3x4(pivot), out var at, out _) && (at - input.mousePosition).magnitude <= SnapReach)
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
            if (snap == Snap.Free || !PlacesPivot) return -1;
            return view.OnScreen().Nearest(snap == Snap.Vertex ? Points : boundsPoints, Frame, cursor, SnapReach, -1, out distance);
        }

        // The pivot of a node other than the picked one nearest the cursor within reach, and how far; -1 for none.
        int NodePick(MeshViewport3D view, Vector2 cursor, out float distance)
            => view.OnScreen().Nearest(nodePivots, Matrix4x4.identity, cursor, SnapReach, edited, out distance);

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
            // Unity's own handle moves the object, the tab's the new pivot, and they look alike: the tab's stands there only
            // once a pivot is being placed, with a line that says so.
            bool handle = PlacesPivot && (snap == Snap.Free || Placed);
            if (handle) HideUnityTools();
            else ShowUnityTools();

            DrawNodePivots(sv, rootToWorld, e);
            if (DrawsBox && e.type == EventType.Repaint)
                using (new Handles.DrawingScope(PivotPalette.Bounds, toWorld)) Handles.DrawLines(boundsEdges);

            var current = toWorld.MultiplyPoint3x4(Vector3.zero);
            var world = toWorld.MultiplyPoint3x4(pivot);
            if (e.type == EventType.Repaint)
            {
                Handles.color = PivotPalette.Current;
                Handles.SphereHandleCap(0, current, Quaternion.identity, HandleUtility.GetHandleSize(current) * .2f, EventType.Repaint);
                Handles.Label(current, $"  {Node.name}: pivot" + (handle && !Placed ? ". " + PlacingWords : ""), EditorStyles.whiteMiniLabel);
                if (handle && Placed)
                {
                    Handles.color = PivotPalette.Pending;
                    Handles.DrawDottedLine(current, world, 4f);
                    Handles.SphereHandleCap(0, world, Quaternion.identity, HandleUtility.GetHandleSize(world) * .24f, EventType.Repaint);
                    Handles.Label(world, "  New pivot. " + PlacingWords, EditorStyles.whiteBoldLabel);
                }
            }

            if (!PlacesPivot) return;
            if (snap == Snap.Bounds) DrawBoundsPoints(sv, toWorld, e);
            if (snap == Snap.Vertex) VertexPicking(sv, toWorld, e);
            if (!handle) return;

            EditorGUI.BeginChangeCheck();
            var rotation = Tools.pivotRotation == PivotRotation.Local ? toWorld.rotation : Quaternion.identity;
            var dragged = Handles.PositionHandle(world, rotation);
            if (EditorGUI.EndChangeCheck() && Mathf.Abs(toWorld.determinant) > 1e-12f)
                SetPivot(Snapped(toWorld.inverse.MultiplyPoint3x4(dragged), toWorld, e.mousePosition));
        }

        const string PlacingWords = "reStruct: the arrows move the new pivot, the object stays";

        // One for every button: a method handed over by its name is a new delegate each time.
        static readonly Handles.CapFunction Dot = Handles.DotHandleCap;

        // Every node's pivot joined to its parent's; a click on one picks that node. A model of thousands of nodes comes through
        // here in every event: its lines are one call, and a pivot off screen is no button.
        void DrawNodePivots(SceneView sv, Matrix4x4 rootToWorld, Event e)
        {
            if (e.type == EventType.Repaint)
                using (new Handles.DrawingScope(PivotPalette.Node, rootToWorld)) Handles.DrawLines(nodeLinks);
            var view = InView.Of(sv);
            Handles.color = PivotPalette.Node;
            for (int i = 0; i < nodePivots.Length; i++)
            {
                if (i == edited) continue;
                var at = rootToWorld.MultiplyPoint3x4(nodePivots[i]);
                float size = HandleUtility.GetHandleSize(at) * .06f, reach = size * 1.6f;
                if (view.Holds(at, reach) && Handles.Button(at, Quaternion.identity, size, reach, Dot)) PickNodeLater(i);
            }
        }

        // Apart from the loop over the nodes: there the lambda would be made for each of them.
        void PickNodeLater(int node) => Later(() => PickNode(node));

        // The 27 points of the bounds as buttons, the one under the cursor larger and lit.
        void DrawBoundsPoints(SceneView sv, Matrix4x4 toWorld, Event e)
        {
            if (e.type == EventType.MouseMove)
            {
                int hover = NearestInScene(boundsPoints, toWorld, e.mousePosition);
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
                if (Handles.Button(at, Quaternion.identity, size, size * 1.4f, Dot)) SetPivot(boundsPoints[i]);
            }
        }

        // The vertex under the cursor is marked; a click puts the pivot on it. The click is the tab's while a vertex is
        // lit; anywhere else it selects objects as it always does.
        void VertexPicking(SceneView sv, Matrix4x4 toWorld, Event e)
        {
            int control = GUIUtility.GetControlID(FocusType.Passive);
            if (e.type == EventType.Layout && hoverVertex >= 0) HandleUtility.AddDefaultControl(control);
            if (e.type == EventType.MouseMove)
            {
                int hover = NearestInScene(Points, toWorld, e.mousePosition);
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
                    int nearest = NearestInScene(boundsPoints, toWorld, at);
                    return nearest >= 0 ? boundsPoints[nearest] : local;
                }
                case Snap.Vertex:
                {
                    int nearest = NearestInScene(Points, toWorld, cursor);
                    return nearest >= 0 ? Points[nearest] : local;
                }
                default:
                    return local;
            }
        }

        // The point of the picked node's space nearest a GUI point of the Scene view, within reach; -1 for none. In screen
        // pixels, the camera's own measure.
        static int NearestInScene(Vector3[] points, Matrix4x4 toWorld, Vector2 cursor)
        {
            var camera = Camera.current;
            if (camera == null) return -1;
            return ScreenProjection.Of(camera).Nearest(points, toWorld, HandleUtility.GUIPointToScreenPixelCoordinate(cursor),
                SnapReach * EditorGUIUtility.pixelsPerPoint, -1, out _);
        }

        // Unity's own move handle stands near the same place: it is hidden while the tab's is shown.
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
