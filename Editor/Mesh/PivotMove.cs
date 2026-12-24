// PivotMove.cs — a model's pivot moved inside its FBX: the Pivot tab's calculation and write.
//
// The pivot of a model is the origin of its root. Moving it to a point P (in the root's space)
// moves every point of every mesh of the FBX by -P, each in its own mesh's space; the faces,
// UVs, normals, colours and nodes stay as they are (FbxStructureWrite's point shifts, checked by
// a trial import before the file is replaced). The objects that show the model are moved by +P
// so that nothing moves in a scene (PivotConsumers): the model's instances in the loaded scenes,
// and its instances in prefab assets.
//
// With Parts keep their pivots the model's root moves as a part does (PlanPart): the nodes right under
// it take -P themselves and the points below them stay, so every node keeps its own pivot.
//
// Read on an event (a selection, a refresh): the target, its meshes in the root's space, and the
// points the Scene view snaps to. Nothing here runs on a repaint.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    /// <summary>A model instance whose pivot can move, as read once for the Pivot tab.</summary>
    internal sealed class PivotTarget
    {
        /// <summary>The instance's root in a scene: the pivot the Scene view shows.</summary>
        public Transform instance;
        /// <summary>The model asset's root.</summary>
        public GameObject model;
        public string fbxPath;
        /// <summary>Each mesh of the model, with its node's placement in the root's space.</summary>
        public readonly List<(string node, Mesh mesh, Matrix4x4 rootFromNode)> meshes = new List<(string, Mesh, Matrix4x4)>();
        /// <summary>
        /// The meshes as the instance shows them, in its root's space (a node the instance places
        /// otherwise than the model, an override or a LOD rebuild, where it stands there): what the
        /// tab draws and picks on. The pivot the tab places is in this space.
        /// </summary>
        public readonly List<(Mesh mesh, Matrix4x4 rootFromNode, Material[] materials)> shown = new List<(Mesh, Matrix4x4, Material[])>();
        /// <summary>The model's node behind each of <see cref="shown"/>.</summary>
        public readonly List<Transform> shownSource = new List<Transform>();
        /// <summary>The model's node of each of <see cref="meshes"/>.</summary>
        public readonly List<Transform> meshNodes = new List<Transform>();
        /// <summary>The model's hierarchy, a parent before its children (the Hierarchy window's order): the root first.</summary>
        public readonly List<PivotNode> nodes = new List<PivotNode>();
        /// <summary>Each mesh's vertices, read once.</summary>
        public readonly Dictionary<Mesh, Vector3[]> vertices = new Dictionary<Mesh, Vector3[]>();
        /// <summary>The model's mesh node that relates the instance to the model (its first).</summary>
        public Transform reference;
        /// <summary>From the instance root's space (the pivot as placed) to the model root's (the pivot written).</summary>
        public Matrix4x4 modelFromShown = Matrix4x4.identity;
        /// <summary>The meshes' points as shown, each once: what vertex snapping picks from.</summary>
        public Vector3[] points = Array.Empty<Vector3>();
        /// <summary>The meshes' bounds as shown.</summary>
        public Bounds bounds;
        /// <summary>Why the pivot cannot be written into the FBX now; null when it can. Only the pivot move: the
        /// hierarchy edits, Split, Merge, Bake Scale and Align go by <see cref="editBlockedBy"/> and their own checks.</summary>
        public string blockedBy;
        /// <summary>What stops every write of the file from this tab (a skinned model); null when nothing does.</summary>
        public string editBlockedBy;
        /// <summary>
        /// The instance's mesh nodes that show another mesh than the model's (a copy left in the scene by an edit
        /// never saved into the FBX): only the pivot move minds them, and <see cref="PivotConsumers.UseModelMeshes"/>
        /// puts the model's meshes back with Undo.
        /// </summary>
        public readonly List<MeshFilter> swapped = new List<MeshFilter>();
        public int triangles;
    }

    /// <summary>A node of the model's hierarchy as the Pivot tab shows it.</summary>
    internal sealed class PivotNode
    {
        /// <summary>The node in the model asset.</summary>
        public Transform model;
        /// <summary>The instance's object for it; null when the instance has none.</summary>
        public Transform shownAt;
        public string name;
        /// <summary>Its path below the model's root; empty for the root.</summary>
        public string path;
        /// <summary>The index of its parent in <see cref="PivotTarget.nodes"/>; -1 for the root.</summary>
        public int parent = -1;
        public int depth;
        public bool hasMesh;
        public int children;
        /// <summary>From the node's space to the instance root's, as the instance places it.</summary>
        public Matrix4x4 shown = Matrix4x4.identity;
        /// <summary>Its meshes and those below it, in its own space (read once, when the node is picked; see <see cref="PivotMove.Shape"/>).</summary>
        public bool shaped;
        public Bounds bounds;
        public Vector3[] points = Array.Empty<Vector3>();
    }

    internal static class PivotMove
    {
        /// <summary>A pivot nearer than this to the current one (relative to the model's size) is no move.</summary>
        const float NoMove = 1e-6f;

        /// <summary>
        /// The model instance <paramref name="selected"/> belongs to: the outermost prefab instance
        /// around it whose source is an FBX model's root. Null with <paramref name="why"/> otherwise.
        /// </summary>
        internal static Transform InstanceOf(GameObject selected, out GameObject model, out string fbxPath, out string why)
        {
            model = null;
            fbxPath = null;
            why = null;
            if (selected == null)
            {
                why = "Nothing is selected";
                return null;
            }
            if (EditorUtility.IsPersistent(selected))
            {
                why = $"'{selected.name}' is selected in the Project window: drag it into a scene and select it there";
                return null;
            }
            var root = PrefabUtility.GetOutermostPrefabInstanceRoot(selected);
            // A model instance nested in another prefab's instance: the nearest instance root that is the model's.
            for (var t = selected.transform; t != null; t = t.parent)
            {
                var source = ModelInstances.ModelOf(t.gameObject, out string path);
                if (source == null || !(AssetImporter.GetAtPath(path) is ModelImporter)) continue;
                model = source;
                fbxPath = path;
                return t;
            }
            why = root == null
                ? $"'{selected.name}' does not come from an FBX file (a plain or an unpacked object)"
                : $"'{root.name}' is a prefab that does not come from an FBX file itself: select the model inside it";
            return null;
        }

        /// <summary>
        /// Reads the model behind <paramref name="instance"/>: its meshes in the root's space, the
        /// points to snap to, and what stands in the way of a write. Main thread; once per event.
        /// </summary>
        /// <param name="known">Each mesh's points and triangle count as read before (taken where the mesh holds no unsaved
        /// change, and filled with what this read reads): the caller drops it when the model's file changes.</param>
        internal static PivotTarget Read(Transform instance, GameObject model, string fbxPath,
            IDictionary<Mesh, (Vector3[] points, int triangles, int stamp)> known = null)
        {
            var target = new PivotTarget { instance = instance, model = model, fbxPath = fbxPath };
            var root = model.transform;
            var unique = new HashSet<Vector3>(ExactVector3Comparer.Instance);
            bool any = false;
            var bounds = new Bounds();
            foreach (var node in root.GetComponentsInChildren<Transform>(true))
            {
                var mesh = MeshOf(node, out bool skinned);
                if (skinned)
                {
                    target.blockedBy ??= $"'{node.name}' is skinned: its points follow its bones, not its node";
                    target.editBlockedBy ??= target.blockedBy;
                    continue;
                }
                if (mesh == null) continue;
                var rootFromNode = root.worldToLocalMatrix * node.localToWorldMatrix;
                target.meshes.Add((node.name, mesh, rootFromNode));
                target.meshNodes.Add(node);
                if (target.reference == null) target.reference = node;
            }
            ReadShown(target);
            ReadNodes(target);
            var vertices = target.vertices;
            foreach (var (mesh, rootFromNode, _) in target.shown)
            {
                if (!vertices.TryGetValue(mesh, out var points))
                {
                    int triangles;
                    (points, triangles) = PointsOf(mesh, known);
                    target.triangles += triangles;
                    vertices.Add(mesh, points);
                }
                foreach (var v in points)
                {
                    var p = rootFromNode.MultiplyPoint3x4(v);
                    if (!unique.Add(p)) continue;
                    if (!any) { bounds = new Bounds(p, Vector3.zero); any = true; }
                    else bounds.Encapsulate(p);
                }
            }
            target.points = unique.ToArray();
            target.bounds = bounds;
            if (target.meshes.Count == 0) target.blockedBy ??= "The model has no mesh to move";
            target.swapped.AddRange(PivotConsumers.Swapped(instance, model));
            target.blockedBy ??= StageBlock() ?? SidecarStore.KeptFor(SidecarStore.Load(fbxPath)) ?? SceneEditBlock(instance, model) ?? InstancedBlock(target) ?? SingularBlock(target) ?? UnsavedBlock(target);
            return target;
        }

        // A mesh's points and triangle count: as read before while the mesh holds no unsaved change and still stands as it
        // was then (its dirty count, vertex count and bounds), else read now and kept for the next read.
        static (Vector3[] points, int triangles) PointsOf(Mesh mesh, IDictionary<Mesh, (Vector3[] points, int triangles, int stamp)> known)
        {
            if (known != null && EditorUtility.IsDirty(mesh)) known.Remove(mesh);
            bool keep = known != null && !EditorUtility.IsDirty(mesh);
            int stamp = keep ? Stamp(mesh) : 0;
            if (keep && known.TryGetValue(mesh, out var kept) && kept.stamp == stamp) return (kept.points, kept.triangles);
            var read = (MeshAccess.Positions(mesh), TriangleCount(mesh));
            if (keep) known[mesh] = (read.Item1, read.Item2, stamp);
            return read;
        }

        // What a mesh edit that is not marked dirty still changes: the vertex count and the bounds the Mesh API recalculates.
        internal static int Stamp(Mesh mesh)
        {
            unchecked
            {
                int hash = EditorUtility.GetDirtyCount(mesh) * 31 + mesh.vertexCount;
                var bounds = mesh.bounds;
                for (int k = 0; k < 3; k++)
                    hash = (hash * 31 + bounds.center[k].GetHashCode()) * 31 + bounds.extents[k].GetHashCode();
                return hash;
            }
        }

        // The model's meshes as the instance places them, and how its root's space relates to the
        // model's through the reference node. A mesh the instance does not show as the model's (the
        // write refuses that) stands where the model puts it.
        static void ReadShown(PivotTarget target)
        {
            var instance = target.instance;
            var modelRoot = target.model.transform;
            var found = new HashSet<Mesh>();
            foreach (var filter in instance.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null || !(PrefabUtility.GetCorrespondingObjectFromOriginalSource(filter) is MeshFilter source)
                    || source.sharedMesh != filter.sharedMesh || !source.transform.IsChildOf(modelRoot)) continue;
                var placed = instance.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                target.shown.Add((filter.sharedMesh, placed, filter.TryGetComponent(out Renderer renderer) ? renderer.sharedMaterials : null));
                target.shownSource.Add(source.transform);
                found.Add(filter.sharedMesh);
                if (source.transform != target.reference) continue;
                var inModel = modelRoot.worldToLocalMatrix * source.transform.localToWorldMatrix;
                if (Mathf.Abs(placed.determinant) > 1e-12f) target.modelFromShown = inModel * placed.inverse;
            }
            for (int i = 0; i < target.meshes.Count; i++)
            {
                var (_, mesh, rootFromNode) = target.meshes[i];
                if (!found.Add(mesh)) continue;
                target.shown.Add((mesh, rootFromNode, null));
                target.shownSource.Add(target.meshNodes[i]);
            }
        }

        // The model's hierarchy, each node where the instance places it (a node the instance lacks where the
        // model puts it), a parent before its children.
        static void ReadNodes(PivotTarget target)
        {
            var modelRoot = target.model.transform;
            var placed = new Dictionary<Transform, Transform>();
            foreach (var t in target.instance.GetComponentsInChildren<Transform>(true))
                if (PrefabUtility.GetCorrespondingObjectFromOriginalSource(t) is Transform source && source.IsChildOf(modelRoot) && !placed.ContainsKey(source))
                    placed.Add(source, t);
            var shownFromModel = Mathf.Abs(target.modelFromShown.determinant) > 1e-12f ? target.modelFromShown.inverse : Matrix4x4.identity;
            var stack = new Stack<(Transform t, int parent, int depth)>();
            stack.Push((modelRoot, -1, 0));
            while (stack.Count > 0)
            {
                var (t, parent, depth) = stack.Pop();
                int index = target.nodes.Count;
                placed.TryGetValue(t, out var at);
                var node = new PivotNode
                {
                    model = t, shownAt = at, name = t.name, parent = parent, depth = depth,
                    path = parent < 0 ? "" : NodePath(target.nodes[parent].path, t.name),
                    hasMesh = MeshOf(t, out _) != null, children = t.childCount,
                };
                if (parent >= 0)
                    node.shown = at != null
                        ? target.instance.worldToLocalMatrix * at.localToWorldMatrix
                        : shownFromModel * (modelRoot.worldToLocalMatrix * t.localToWorldMatrix);
                target.nodes.Add(node);
                for (int c = t.childCount - 1; c >= 0; c--) stack.Push((t.GetChild(c), index, depth + 1));
            }
        }

        static string NodePath(string parent, string name) => parent.Length == 0 ? name : parent + "/" + name;

        /// <summary>
        /// The points and bounds of a node's meshes and of those below it, in the node's space: what the
        /// tab snaps to while that node is picked. Read once per node, on the event that picks it. The
        /// root's are the model's.
        /// </summary>
        internal static void Shape(PivotTarget target, int index)
        {
            var node = target.nodes[index];
            if (node.shaped) return;
            node.shaped = true;
            if (index == 0)
            {
                node.bounds = target.bounds;
                node.points = target.points;
                return;
            }
            if (Mathf.Abs(node.shown.determinant) < 1e-12f) return;
            var nodeFromRoot = node.shown.inverse;
            var unique = new HashSet<Vector3>(ExactVector3Comparer.Instance);
            bool any = false;
            var bounds = new Bounds();
            for (int k = 0; k < target.shown.Count; k++)
            {
                var source = target.shownSource[k];
                var (mesh, placed, _) = target.shown[k];
                if (source == null || !source.IsChildOf(node.model) || !target.vertices.TryGetValue(mesh, out var points)) continue;
                var toNode = nodeFromRoot * placed;
                foreach (var v in points)
                {
                    var p = toNode.MultiplyPoint3x4(v);
                    if (!unique.Add(p)) continue;
                    if (!any) { bounds = new Bounds(p, Vector3.zero); any = true; }
                    else bounds.Encapsulate(p);
                }
            }
            node.points = unique.ToArray();
            node.bounds = bounds;
        }

        static Mesh MeshOf(Transform node, out bool skinned)
        {
            skinned = false;
            if (node.TryGetComponent(out SkinnedMeshRenderer skin) && skin.sharedMesh != null)
            {
                skinned = true;
                return skin.sharedMesh;
            }
            return node.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;
        }

        static int TriangleCount(Mesh mesh)
        {
            long count = 0;
            for (int s = 0; s < mesh.subMeshCount; s++)
                if (mesh.GetTopology(s) == MeshTopology.Triangles) count += mesh.GetIndexCount(s) / 3;
            return (int)Math.Min(int.MaxValue, count);
        }

        // The selected instance must take the move as the model does: its meshes the model's, placed as
        // in the model (the write checks every other instance the same way).
        static string SceneEditBlock(Transform instance, GameObject model) => PivotConsumers.Mismatch(instance, model);

        // Prefab Mode shows a prefab's contents in a stage of its own, which neither the loaded scenes nor
        // the saved prefab assets hold: an instance there, unsaved, would not be kept in place.
        internal static string StageBlock()
            => PrefabStageUtility.GetCurrentPrefabStage() != null
                ? "A prefab is open for editing (Prefab Mode): save and close it first, then work from a scene"
                : null;

        // One mesh on several nodes moves under each of them by one shift: only where they stand alike.
        static string InstancedBlock(PivotTarget target)
        {
            foreach (var group in target.meshes.GroupBy(m => m.mesh))
            {
                var first = group.First().rootFromNode;
                if (group.Skip(1).Any(other => !CollisionConsumers.SameMatrix(other.rootFromNode, first)))
                    return $"'{group.Key.name}' is shown by several nodes placed differently ({string.Join(", ", group.Select(g => g.node))}): its points cannot move for all of them";
            }
            return null;
        }

        // A node scaled to nothing along an axis has no inverse: its points cannot take a root-space move.
        static string SingularBlock(PivotTarget target)
        {
            foreach (var (node, _, rootFromNode) in target.meshes)
                if (Mathf.Abs(rootFromNode.determinant) < 1e-12f)
                    return $"'{node}' is scaled to zero along an axis: its points cannot follow the pivot; give it a scale first";
            return null;
        }

        // A mesh of the file changed in memory (Apply to Mesh, marked dirty) and not saved: the import
        // after the write would drop that change without a word.
        internal static string UnsavedBlock(PivotTarget target)
        {
            foreach (var (_, mesh, _) in target.meshes)
                if (mesh != null && EditorUtility.IsDirty(mesh))
                    return $"'{mesh.name}' has changes from another tab that are not in the FBX yet: press Overwrite FBX below first (or take them back in that tab)";
            return null;
        }

        // ── Snapping ──

        /// <summary>
        /// The 27 points of a box a pivot snaps to: each axis at its minimum, centre or maximum
        /// (corners, edge middles, face centres and the centre). Index = x + 3·y + 9·z, each 0..2.
        /// </summary>
        internal static Vector3[] BoundsPoints(Bounds bounds)
        {
            var points = new Vector3[27];
            for (int z = 0; z < 3; z++)
                for (int y = 0; y < 3; y++)
                    for (int x = 0; x < 3; x++)
                        points[x + 3 * y + 9 * z] = new Vector3(Along(bounds, 0, x), Along(bounds, 1, y), Along(bounds, 2, z));
            return points;
        }

        /// <summary>The 27 points of an oriented box, as <see cref="BoundsPoints"/> gives them for an axis-aligned one.</summary>
        internal static Vector3[] BoxPoints(MeshGeometry.OrientedBounds box)
        {
            var points = new Vector3[27];
            var middle = (box.min + box.max) * .5f;
            for (int z = 0; z < 3; z++)
                for (int y = 0; y < 3; y++)
                    for (int x = 0; x < 3; x++)
                    {
                        var local = new Vector3(x == 0 ? box.min.x : x == 1 ? middle.x : box.max.x,
                            y == 0 ? box.min.y : y == 1 ? middle.y : box.max.y, z == 0 ? box.min.z : z == 1 ? middle.z : box.max.z);
                        points[x + 3 * y + 9 * z] = box.Point(local);
                    }
            return points;
        }

        /// <summary>The 12 edges of an oriented box as point pairs.</summary>
        internal static void BoxEdges(MeshGeometry.OrientedBounds box, List<Vector3> pairs)
        {
            pairs.Clear();
            Vector3 min = box.min, max = box.max;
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
                        pairs.Add(box.Point(from));
                        pairs.Add(box.Point(to));
                    }
            }
        }

        /// <summary>Each mesh's points and triangles as read on the main thread, with where they stand in the node's space.</summary>
        internal sealed class FacesRead
        {
            internal readonly List<(Vector3[] vertices, int[] triangles, Matrix4x4 toNode)> meshes = new List<(Vector3[], int[], Matrix4x4)>();

            /// <summary>The meshes in the node's space, as one list of points and triangles. Any thread.</summary>
            internal (Vector3[] positions, int[] indices) Combine()
            {
                int vertexCount = 0, indexCount = 0;
                foreach (var (vertices, triangles, _) in meshes)
                {
                    vertexCount += vertices.Length;
                    indexCount += triangles.Length;
                }
                var positions = new Vector3[vertexCount];
                var indices = new int[indexCount];
                int v = 0, t = 0;
                foreach (var (vertices, triangles, toNode) in meshes)
                {
                    int start = v;
                    foreach (var p in vertices) positions[v++] = toNode.MultiplyPoint3x4(p);
                    foreach (int i in triangles) indices[t++] = start + i;
                }
                return (positions, indices);
            }
        }

        /// <summary>
        /// The triangles of the meshes at node <paramref name="index"/> and below it (none when it shows none) read into <paramref name="into"/> a mesh a step (main thread: a mesh's arrays are
        /// a Unity call); <see cref="FacesRead.Combine"/> puts them in the node's space on a worker.
        /// </summary>
        internal static IEnumerator<float> ReadingFaces(PivotTarget target, int index, FacesRead into)
        {
            var node = target.nodes[index];
            if (Mathf.Abs(node.shown.determinant) < 1e-12f) yield break;
            var nodeFromRoot = node.shown.inverse;
            for (int k = 0; k < target.shown.Count; k++)
            {
                var source = target.shownSource[k];
                var (mesh, placed, _) = target.shown[k];
                if (mesh == null || source == null || !source.IsChildOf(node.model)) continue;
                var readable = MeshAccess.Readable(mesh, out bool copy);
                try { into.meshes.Add((readable.vertices, readable.triangles, nodeFromRoot * placed)); }
                finally
                {
                    if (copy) UnityEngine.Object.DestroyImmediate(readable);
                }
                yield return (k + 1f) / target.shown.Count;
            }
        }

        /// <summary>The box's minimum (0), centre (1) or maximum (2) along an axis.</summary>
        internal static float Along(Bounds bounds, int axis, int at) => at switch
        {
            0 => bounds.min[axis],
            1 => bounds.center[axis],
            _ => bounds.max[axis],
        };

        /// <summary>
        /// Which of minimum (0), centre (1), maximum (2) <paramref name="value"/> stands at along the
        /// axis, within a millionth of the box's size; -1 for none.
        /// </summary>
        internal static int AtAlong(Bounds bounds, int axis, float value)
        {
            float tolerance = Mathf.Max(bounds.size.magnitude, 1f) * 1e-6f;
            for (int at = 0; at < 3; at++)
                if (Mathf.Abs(Along(bounds, axis, at) - value) <= tolerance) return at;
            return -1;
        }

        // ── The box's side that faces down ──

        /// <summary>A box along the node's own axes in the form the least box has.</summary>
        internal static MeshGeometry.OrientedBounds AlongAxes(Bounds bounds) => new MeshGeometry.OrientedBounds
        {
            axes = new[] { Vector3.right, Vector3.up, Vector3.forward }, min = bounds.min, max = bounds.max,
        };

        /// <summary>
        /// The side of a box that faces <paramref name="direction"/> best where <paramref name="placed"/> puts it: twice its
        /// axis, plus one for the side at the axis's maximum. <paramref name="facing"/>: how well, 1 for straight.
        /// </summary>
        internal static int SideFacing(MeshGeometry.OrientedBounds box, Matrix4x4 placed, Vector3 direction, out float facing)
        {
            // A side's normal goes by the inverse transpose: on a node scaled differently along its axes a side does not
            // turn as an edge does.
            var normals = Mathf.Abs(placed.determinant) > 1e-12f ? placed.inverse.transpose : placed;
            int best = 2;
            facing = float.MinValue;
            direction = direction.normalized;
            for (int axis = 0; axis < 3; axis++)
            {
                float along = Vector3.Dot(normals.MultiplyVector(box.axes[axis]).normalized, direction);
                for (int end = 0; end < 2; end++)
                {
                    float at = end == 0 ? -along : along;
                    if (at <= facing + 1e-5f) continue;
                    facing = at;
                    best = axis * 2 + end;
                }
            }
            return best;
        }

        /// <summary>How straight a side must face the floor of the scene for the object to count as standing on it.</summary>
        const float StandsStraight = .985f;

        /// <summary>
        /// The side of a box the object stands on: the one facing down in the scene where <paramref name="inScene"/> puts it,
        /// or, where it is tilted there, the one facing down as the model stands in its own file (<paramref name="inModel"/>).
        /// </summary>
        internal static int BottomSide(MeshGeometry.OrientedBounds box, Matrix4x4 inScene, Matrix4x4 inModel)
        {
            int side = SideFacing(box, inScene, Vector3.down, out float facing);
            return facing >= StandsStraight ? side : SideFacing(box, inModel, Vector3.down, out _);
        }

        /// <summary>The middle of a side (<see cref="SideFacing"/>), in the space the box is in.</summary>
        internal static Vector3 SideCentre(MeshGeometry.OrientedBounds box, int side)
        {
            var at = (box.min + box.max) * .5f;
            int axis = side / 2;
            at[axis] = side % 2 == 0 ? box.min[axis] : box.max[axis];
            return box.Point(at);
        }

        // ── A node's space in metres ──

        /// <summary>
        /// How many metres of the scene one unit is along each axis of a node <paramref name="placed"/> puts there (100 along
        /// each is common for a file from Blender); 1 along an axis scaled to nothing.
        /// </summary>
        internal static Vector3 MetresPerUnit(Matrix4x4 placed)
        {
            var metres = Vector3.one;
            for (int axis = 0; axis < 3; axis++)
            {
                float length = ((Vector3)placed.GetColumn(axis)).magnitude;
                if (length > 1e-9f) metres[axis] = length;
            }
            return metres;
        }

        /// <summary>A point of a node's space, in metres of the scene along the node's axes.</summary>
        internal static Vector3 ToMetres(Vector3 inNode, Vector3 metresPerUnit) => Vector3.Scale(inNode, metresPerUnit);

        /// <summary>Metres along a node's axes as a point of its space.</summary>
        internal static Vector3 FromMetres(Vector3 metres, Vector3 metresPerUnit)
            => new Vector3(metres.x / metresPerUnit.x, metres.y / metresPerUnit.y, metres.z / metresPerUnit.z);

        /// <summary>
        /// What goes with the model's own pivot when it moves: the meshes stay, the nodes below the root keep their places
        /// against it, so their pivots shift. Null for a model of one node.
        /// </summary>
        /// <param name="keep">The nodes below the root keep their pivots (PivotWriting's keepParts).</param>
        internal static string MovesAlong(int parts, int empties, bool keep = false)
        {
            if (parts + empties <= 0) return null;
            if (keep) return $"Its {(parts == 0 ? "empty nodes" : empties == 0 ? "parts" : "parts and empty nodes")} keep their pivots; only the model's own moves.";
            string part = MeshValidation.Plural(parts, "part", "parts"), empty = MeshValidation.Plural(empties, "empty node", "empty nodes");
            string what = parts > 0 && empties > 0 ? $"The pivots of its {part} and {empty} move"
                : parts > 0 ? parts == 1 ? $"The pivot of its {part} moves" : $"The pivots of its {part} move"
                : $"Its {empty} {(empties == 1 ? "moves" : "move")}";
            return what + " by the same distance." +
                (parts > 0 ? " A part that turns on its own, such as a door, will then turn around another line." : "") +
                " To move one pivot alone, pick its row in the tree.";
        }

        /// <summary>
        /// The point of <paramref name="screen"/> nearest to <paramref name="cursor"/>, within
        /// <paramref name="reach"/> (screen units); -1 when none is that near. Ties go to the first.
        /// </summary>
        internal static int Nearest(IReadOnlyList<Vector2> screen, Vector2 cursor, float reach)
        {
            int best = -1;
            float bestDistance = reach * reach;
            for (int i = 0; i < screen.Count; i++)
            {
                float d = (screen[i] - cursor).sqrMagnitude;
                if (d <= bestDistance && (best < 0 || d < bestDistance))
                {
                    best = i;
                    bestDistance = d;
                }
            }
            return best;
        }

        /// <summary>Whether <paramref name="pivot"/> is no move from the current pivot for a model of these bounds.</summary>
        internal static bool IsNoMove(Vector3 pivot, Bounds bounds) => pivot.magnitude <= NoMove * Mathf.Max(1f, bounds.size.magnitude);

        /// <summary>
        /// The shift of a mesh's points in its own space for a pivot moved to <paramref name="pivot"/>
        /// (root space): the root-space move -pivot taken through the node's placement.
        /// </summary>
        internal static Vector3 MeshOffset(Matrix4x4 rootFromNode, Vector3 pivot) => rootFromNode.inverse.MultiplyVector(-pivot);

        /// <summary>
        /// Where a moved instance root stands so its meshes stay put: its local position plus the
        /// pivot (root space) through its rotation and scale.
        /// </summary>
        internal static Vector3 MovedPosition(Vector3 localPosition, Quaternion localRotation, Vector3 localScale, Vector3 pivot)
            => localPosition + localRotation * Vector3.Scale(localScale, pivot);

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        // ── The write ──

        /// <summary>
        /// A point shift per mesh, a mesh a step: the mesh's own offset, and the points its import must have after it;
        /// <paramref name="refused"/> hears why the shifts cannot be planned, and the steps end there.
        /// </summary>
        internal static IEnumerator<float> PlanningShifts(PivotTarget target, Vector3 pivot, FbxStructurePlan plan, Action<string> refused)
        {
            var groups = target.meshes.GroupBy(m => m.mesh).ToList();
            for (int g = 0; g < groups.Count; g++)
            {
                var group = groups[g];
                var mesh = group.Key;
                if (plan.pointShifts.Any(s => s.name == mesh.name))
                {
                    refused($"Two meshes of the model are named '{mesh.name}': the FBX cannot tell which is which");
                    yield break;
                }
                var offset = MeshOffset(group.First().rootFromNode, pivot);
                var readable = MeshAccess.Readable(mesh, out bool copy);
                try
                {
                    var expected = readable.vertices;
                    for (int i = 0; i < expected.Length; i++) expected[i] += offset;
                    plan.pointShifts.Add(new FbxStructurePlan.PointShift { name = mesh.name, offset = offset, expected = expected });
                }
                finally { if (copy) Object.DestroyImmediate(readable); }
                yield return (g + 1f) / groups.Count;
            }
        }

        /// <summary>
        /// The children of <paramref name="part"/> that move with it when its pivot moves: collision nodes
        /// (a _COL name) with nothing below them, standing against it with no turn or scale. Their points
        /// take the part's shift, so a MeshCollider on the part showing their mesh stays on it.
        /// </summary>
        internal static List<Transform> Carried(Transform part)
        {
            var carried = new List<Transform>();
            for (int i = 0; i < part.childCount; i++)
            {
                var child = part.GetChild(i);
                if (child.childCount > 0 || !MeshNaming.IsCollision(child.name)) continue;
                if (!StandsUnturned(child)) continue;
                carried.Add(child);
            }
            return carried;
        }

        /// <summary>
        /// The FBX write of a part's pivot moved to <paramref name="pivot"/> (the node's own space): the
        /// node's move, its children kept in place, and the shift of its own points and those of the
        /// children it carries. The model's root as the part: the model's own pivot, every node below it kept
        /// where it is with its pivot. A refusal, or null.
        /// </summary>
        internal static string PlanPart(PivotTarget target, Transform part, Vector3 pivot, FbxStructurePlan plan)
        {
            if (target.meshes.Count == 0) return "The model has no mesh through which its FBX can be placed";
            var modelRoot = target.model.transform;
            bool ofRoot = part == modelRoot;
            var move = new FbxStructurePlan.NodeMove
            {
                ofRoot = ofRoot,
                path = CollisionHierarchyAnalyzer.RelativePath(modelRoot, part),
                pivot = pivot,
                rootFromNode = modelRoot.worldToLocalMatrix * part.localToWorldMatrix,
                // The root's place in the file is the model's, and stays.
                expected = ofRoot ? part.localPosition : MovedPosition(part.localPosition, part.localRotation, part.localScale, pivot),
            };
            // Unity's space is related to the file's through a mesh: the part's own, else the model's first.
            int own = target.meshNodes.IndexOf(part);
            var reference = target.meshes[own >= 0 ? own : 0];
            move.referenceMesh = reference.mesh.name;
            move.rootFromReference = reference.rootFromNode;
            var carried = Carried(part);
            foreach (var node in carried.Prepend(part))
            {
                if (node != part) move.carried.Add(CollisionHierarchyAnalyzer.RelativePath(modelRoot, node));
                if (!node.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null) continue;
                if (plan.pointShifts.Any(s => s.name == filter.sharedMesh.name))
                    return $"Two meshes of the model are named '{filter.sharedMesh.name}': the FBX cannot tell which is which";
                Reshift(plan, filter.sharedMesh, -pivot);
            }
            for (int i = 0; i < part.childCount; i++)
            {
                var child = part.GetChild(i);
                if (!carried.Contains(child)) move.kept.Add((CollisionHierarchyAnalyzer.RelativePath(modelRoot, child), child.localPosition - pivot));
            }
            plan.nodeMoves.Add(move);
            return null;
        }

        /// <summary>
        /// The shift of <paramref name="mesh"/>'s points set to <paramref name="offset"/> (its own space),
        /// with the points its import must have after it; added when the plan has none for it.
        /// </summary>
        internal static void Reshift(FbxStructurePlan plan, Mesh mesh, Vector3 offset)
        {
            var shift = plan.pointShifts.FirstOrDefault(s => s.name == mesh.name);
            if (shift == null)
            {
                shift = new FbxStructurePlan.PointShift { name = mesh.name };
                plan.pointShifts.Add(shift);
            }
            var readable = MeshAccess.Readable(mesh, out bool copy);
            try
            {
                var expected = readable.vertices;
                for (int i = 0; i < expected.Length; i++) expected[i] += offset;
                shift.offset = offset;
                shift.expected = expected;
            }
            finally { if (copy) Object.DestroyImmediate(readable); }
        }

        /// <summary>
        /// Imports the edited <paramref name="document"/> once with the source's settings and checks
        /// that each shifted mesh came back with every vertex where its shift put it. Throws a refusal
        /// naming the first that did not, and the file is left as it was.
        /// </summary>
        internal static void Verify(FbxSourceDocument document, string sourceFbxPath, FbxStructurePlan plan)
        {
            var shifts = plan.pointShifts;
            // A compressed import quantizes the points the expectation was made from; the copy is not.
            bool compressed = AssetImporter.GetAtPath(sourceFbxPath) is ModelImporter importer
                && importer.meshCompression != ModelImporterMeshCompression.Off;
            string problem = FbxChannelWrite.ImportEditedCopy(document, sourceFbxPath, path =>
            {
                var meshes = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().ToList();
                foreach (var shift in shifts)
                {
                    var mesh = meshes.FirstOrDefault(m => m.name == shift.name);
                    string why = mesh == null ? "is not in the edited file" : Difference(mesh.vertices, shift.expected, compressed);
                    if (why != null) return $"'{shift.name}' {why}";
                }
                return plan.nodeMoves.Count == 0 ? null : NodePlacement(AssetDatabase.LoadAssetAtPath<GameObject>(path), plan.nodeMoves);
            });
            if (problem != null)
                throw new FbxStructureRefusalException($"{problem}; the pivot was not moved and the file is unchanged");
        }

        /// <summary>
        /// Null when each moved node of <paramref name="imported"/> and each child it keeps in place import
        /// where the move puts them; else which does not.
        /// </summary>
        internal static string NodePlacement(GameObject imported, List<FbxStructurePlan.NodeMove> moves)
        {
            if (imported == null) return "the edited file imports no model";
            foreach (var move in moves)
            {
                string why = move.ofRoot ? null : Placed(imported.transform, move.path, move.expected);
                if (why != null) return why;
                foreach (var (path, expected) in move.kept)
                    if ((why = Placed(imported.transform, path, expected)) != null) return why;
            }
            return null;
        }

        static string Placed(Transform root, string path, Vector3 expected)
        {
            string name = CollisionHierarchyAnalyzer.NodeName(path);
            var node = CollisionHierarchyAnalyzer.Find(root, path);
            if (node == null) return $"'{name}' is not in the edited file";
            float tolerance = 1e-5f * Mathf.Max(1f, expected.magnitude);
            float off = Vector3.Distance(node.localPosition, expected);
            return off <= tolerance ? null : $"'{name}' imports {off:G3} from where the move puts it";
        }

        /// <summary>
        /// Null when <paramref name="imported"/> lies on <paramref name="expected"/>; else how it does not.
        /// Vertex by vertex when the two match so; else as point sets, since an import that generates
        /// lightmap UVs splits the vertices otherwise than the trial import of the file (which does not).
        /// </summary>
        internal static string Difference(Vector3[] imported, Vector3[] expected, bool compressed)
        {
            if (expected.Length == 0)
                return imported.Length == 0 ? null : $"imports with {imported.Length} vertices instead of none";
            if (imported.Length == 0) return $"imports with no vertices instead of {expected.Length}";
            var bounds = new Bounds(expected[0], Vector3.zero);
            foreach (var p in expected) bounds.Encapsulate(p);
            float scale = Mathf.Max(1f, bounds.size.magnitude, bounds.center.magnitude);
            float tolerance = (compressed ? 1e-2f : 1e-5f) * scale;
            if (imported.Length == expected.Length)
            {
                float farthest = 0f;
                for (int i = 0; i < expected.Length; i++) farthest = Mathf.Max(farthest, Vector3.Distance(imported[i], expected[i]));
                if (farthest <= tolerance) return null;
            }
            float far = Mathf.Max(Farthest(imported, expected, tolerance), Farthest(expected, imported, tolerance));
            return far <= tolerance ? null : $"imports with a vertex {far:G3} from where the move puts it";
        }

        // The farthest any point of from lies from the nearest point of to, exact up to tolerance (the
        // first point farther is measured against every point of to and returned).
        static float Farthest(Vector3[] from, Vector3[] to, float tolerance)
        {
            var cells = new Dictionary<(int, int, int), List<Vector3>>();
            (int, int, int) Cell(Vector3 p) => (Mathf.FloorToInt(p.x / tolerance), Mathf.FloorToInt(p.y / tolerance), Mathf.FloorToInt(p.z / tolerance));
            foreach (var p in to)
            {
                var key = Cell(p);
                if (!cells.TryGetValue(key, out var list)) cells[key] = list = new List<Vector3>();
                list.Add(p);
            }
            float farthest = 0f;
            foreach (var p in from)
            {
                var (cx, cy, cz) = Cell(p);
                float nearest = float.MaxValue;
                for (int x = cx - 1; x <= cx + 1; x++)
                    for (int y = cy - 1; y <= cy + 1; y++)
                        for (int z = cz - 1; z <= cz + 1; z++)
                            if (cells.TryGetValue((x, y, z), out var list))
                                foreach (var q in list) nearest = Mathf.Min(nearest, Vector3.Distance(p, q));
                if (nearest > tolerance)
                {
                    foreach (var q in to) nearest = Mathf.Min(nearest, Vector3.Distance(p, q));
                    return nearest;
                }
                farthest = Mathf.Max(farthest, nearest);
            }
            return farthest;
        }
#endif

        /// <summary>
        /// Whether <paramref name="node"/> stands against its parent with no turn and no scale, compared by
        /// the rotation's components (Quaternion.Angle reads small turns as none).
        /// </summary>
        internal static bool StandsUnturned(Transform node)
        {
            var q = node.localRotation;
            return Mathf.Abs(q.x) + Mathf.Abs(q.y) + Mathf.Abs(q.z) <= 1e-6f && (node.localScale - Vector3.one).sqrMagnitude <= 1e-10f;
        }

        /// <summary>The three numbers of <paramref name="v"/>, each written by <paramref name="format"/>.</summary>
        internal static string Axes(Vector3 v, string format, string between)
            => string.Join(between, UiNumber.Of(v.x, format), UiNumber.Of(v.y, format), UiNumber.Of(v.z, format));

        internal static string Format(Vector3 v) => $"({Axes(v, "0.####", ", ")})";

        /// <summary>A size or a move in metres, to the millimetre.</summary>
        internal static string Metres(Vector3 v) => $"{Axes(v, "0.###", " × ")} m";
    }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
    /// <summary>
    /// A pivot write in the steps a tab's <c>UiJob</c> runs, so the editor never waits on all of it:
    /// <see cref="Checking"/> (the blocks and each mesh's shift), <see cref="Scanning"/> (the instances in
    /// the scenes and the prefabs, a few a frame), <see cref="Writing"/> (the FBX edited in steps; its save
    /// with the import is the last of them and cannot be split), <see cref="Applying"/> (the instances kept
    /// in place, a prefab asset a step). Between them <see cref="Closed"/> takes the scenes that are not open and <see cref="KeepFiles"/>
    /// copies what the write changes. Each step does nothing once one before it ended the write (<see cref="Over"/>).
    /// Once the file is written its instances must follow: a job cancelled then calls
    /// <see cref="FinishApplying"/>, which does the rest at once.
    /// </summary>
    internal sealed class PivotWriting : IDisposable
    {
        readonly PivotTarget target;
        readonly Vector3 pivot;
        // The part whose pivot moves (pivot then in its own space); null for the model's.
        readonly Transform part;
        // The node moved as a part is, everything below it kept in place with its pivot: the part, or the model's root when
        // its parts keep their pivots (then at inModel). Null: the meshes' points move under the nodes, whose pivots go along.
        readonly Transform moving;
        readonly string file;
        readonly FbxStructurePlan plan = new FbxStructurePlan();
        Vector3 inModel;
        PivotConsumers consumers;
        IEnumerator<float> applying;
        FbxWriteOutcome outcome;
        bool relinkFailed;
        // The files the write changes as they were before it, and those files, gathered once the instances are known.
        FileBackup backup;
        bool filesKept;
        readonly List<string> toKeep = new List<string>();
        readonly List<string> keepNotes = new List<string>();
        // The scenes not open that place the model, named in the result: their copies are not kept in place.
        IReadOnlyList<string> leftBehind = Array.Empty<string>();
        bool watching, changedMeanwhile;
        // While the file is written: a change of an asset counts unless it is one of the write's temporary copies.
        bool writingFile;

        /// <summary>What happened, once the write is over; null while it goes on.</summary>
        internal string Line { get; private set; }
        internal UiState State { get; private set; } = UiState.Error;
        /// <summary>Whether the file was replaced: the pivot is moved, even when what followed failed.</summary>
        internal bool Committed { get; private set; }
        /// <summary>Where the files the write changed are kept as they were before it; null before <see cref="Dispose"/>, or when nothing was written.</summary>
        internal string BackupFolder { get; private set; }
        const string LogPrefix = "[Pivot] ";

        internal bool Over => Line != null;
        internal string File => file;

        /// <param name="keepParts">With the model's own pivot: the nodes below its root keep theirs.</param>
        internal PivotWriting(PivotTarget target, Vector3 pivot, Transform part = null, bool keepParts = false)
        {
            this.target = target;
            this.pivot = pivot;
            this.part = part != null && part != target.model.transform ? part : null;
            moving = Moving(target.model, this.part, keepParts);
            file = System.IO.Path.GetFileName(target.fbxPath);
        }

        /// <summary>
        /// The node a write moves with everything below it kept in place, pivots and all: <paramref name="part"/>, or the
        /// model's root when the model's own pivot moves alone (<paramref name="keepParts"/>); null when its parts' go along.
        /// </summary>
        internal static Transform Moving(GameObject model, Transform part, bool keepParts)
            => part != null ? part : keepParts && model.transform.childCount > 0 ? model.transform : null;

        public void Dispose()
        {
            Watch(false);
            plan.Dispose();
            CloseBackup();
        }

        // ── The way back ──

        // What the write changes on disk: the FBX, the sidecar beside it, the prefab assets set back in place. The file of an
        // open scene with instances in it is not written by it, but the scene is changed and will be saved: its file as it
        // stands now goes with the others. Main thread: the instances name their scenes.
        void GatherFiles()
        {
            backup = FileBackup.Detached(part != null ? $"pivot of '{part.name}' moved in '{target.fbxPath}'" : $"pivot moved in '{target.fbxPath}'", target.fbxPath);
            toKeep.Add(target.fbxPath);
            string sidecar = SidecarStore.PathFor(target.fbxPath);
            if (System.IO.File.Exists(sidecar)) toKeep.Add(sidecar);
            toKeep.AddRange(consumers.PrefabFiles);
            foreach (string scene in consumers.SceneFiles())
            {
                toKeep.Add(scene);
                keepNotes.Add($"'{scene}' was open: its instances of the model were moved in the scene, which this write does not save");
            }
        }

        /// <summary>
        /// Copies the files the write changes, once, before any of them is written: Undo brings back only the scenes. A
        /// worker's stage (a level's scene is large).
        /// </summary>
        internal void KeepFiles(System.Threading.CancellationToken token)
        {
            if (Over || filesKept || backup == null) return;
            filesKept = true;
            foreach (string path in toKeep)
            {
                token.ThrowIfCancellationRequested();
                backup.Add(path);
            }
        }

        void CloseBackup()
        {
            if (backup == null) return;
            if (!Committed) backup.Discard();
            else
            {
                foreach (string note in keepNotes) backup.AddNote(note);
                if (leftBehind.Count > 0) backup.AddNote("not open, so the copies they place, or what they add to them, are shifted by the move: " + string.Join(", ", leftBehind));
                if (ClosedUnread) backup.AddNote("scenes that were not open were not looked for: the project does not save them as text");
                if (Line != null) backup.AddNote(Line);
                backup.Dispose();
                if (backup.Any) BackupFolder = backup.Folder;
            }
            backup = null;
        }

        // ── Scenes that are not open ──

        /// <summary>
        /// The scenes <paramref name="found"/> that are not open and place the model: with <paramref name="goOn"/> the write
        /// goes on and its result names them; else it ends here with nothing written, and <see cref="Waits"/> holds them.
        /// </summary>
        internal void Closed(IReadOnlyList<string> found, bool goOn)
        {
            if (Over || found == null || found.Count == 0) return;
            leftBehind = found;
            if (goOn) return;
            Waits = found;
            bool one = found.Count == 1;
            End($"Not written yet: {(one ? "a scene that is not open places this model or adds" : found.Count + " scenes that are not open place this model or add")} something to it, which would be shifted by the move: " +
                $"{PivotClosedScenes.Names(found)}. Open {(one ? "it beside this scene, so that it is" : "them beside this scene, so that they are")} set right too, or move the pivot anyway.", UiState.Warning);
        }

        /// <summary>The scenes that are not open could not be looked for (<see cref="PivotClosedScenes.CanLook"/>): said with the result.</summary>
        internal bool ClosedUnread { get; set; }

        /// <summary>The scenes the write waits for the user's word about; null when it does not.</summary>
        internal IReadOnlyList<string> Waits { get; private set; }

        // The editor runs between the steps: an object changed while the instances were read (one moved,
        // duplicated, deleted) makes the values read stale, so the file is not written on them.
        void Watch(bool on)
        {
            if (watching)
            {
                ObjectChangeEvents.changesPublished -= Changed;
                EditorApplication.projectChanged -= ProjectChanged;
            }
            watching = on;
            if (!on) return;
            ObjectChangeEvents.changesPublished += Changed;
            EditorApplication.projectChanged += ProjectChanged;
        }

        // An asset made, moved, duplicated, deleted or imported meanwhile (a prefab that may hold the model).
        // While the file is written the write's own temporary imports change the project: the asset events, which
        // name their asset, tell the others.
        void ProjectChanged()
        {
            if (!writingFile) changedMeanwhile = true;
        }

        // The temporary copies seen while the file is written, by GUID: one deleted has no path left to tell it by.
        readonly HashSet<UnityEditor.GUID> temporary = new HashSet<UnityEditor.GUID>();

        // An asset event of one of the write's temporary copies, which do not count.
        bool Temporary(ref ObjectChangeEventStream stream, int i)
        {
            UnityEditor.GUID guid;
            switch (stream.GetEventType(i))
            {
                case ObjectChangeKind.CreateAssetObject: { stream.GetCreateAssetObjectEvent(i, out var e); guid = e.guid; break; }
                case ObjectChangeKind.ChangeAssetObjectProperties: { stream.GetChangeAssetObjectPropertiesEvent(i, out var e); guid = e.guid; break; }
                case ObjectChangeKind.DestroyAssetObject: { stream.GetDestroyAssetObjectEvent(i, out var e); guid = e.guid; break; }
                default: return false;
            }
            if (temporary.Contains(guid)) return true;
            if (!FbxChannelWrite.IsTemporary(AssetDatabase.GUIDToAssetPath(guid.ToString()))) return false;
            temporary.Add(guid);
            return true;
        }

        static bool IsAssetChange(ObjectChangeKind kind)
            => kind == ObjectChangeKind.CreateAssetObject || kind == ObjectChangeKind.ChangeAssetObjectProperties
            || kind == ObjectChangeKind.DestroyAssetObject || kind == ObjectChangeKind.UpdatePrefabInstances;

        // A change of an asset, or of an object in an open scene: the prefab contents the scan loads stand in
        // preview scenes, and do not count.
        void Changed(ref ObjectChangeEventStream stream)
        {
            for (int i = 0; i < stream.length && !changedMeanwhile; i++)
            {
                if (IsAssetChange(stream.GetEventType(i)))
                {
                    if (writingFile && Temporary(ref stream, i)) continue;
                    changedMeanwhile = true;
                    break;
                }
                UnityEngine.SceneManagement.Scene scene;
                switch (stream.GetEventType(i))
                {
                    case ObjectChangeKind.ChangeScene: { stream.GetChangeSceneEvent(i, out var e); scene = e.scene; break; }
                    case ObjectChangeKind.CreateGameObjectHierarchy: { stream.GetCreateGameObjectHierarchyEvent(i, out var e); scene = e.scene; break; }
                    case ObjectChangeKind.ChangeGameObjectStructureHierarchy: { stream.GetChangeGameObjectStructureHierarchyEvent(i, out var e); scene = e.scene; break; }
                    case ObjectChangeKind.ChangeGameObjectStructure: { stream.GetChangeGameObjectStructureEvent(i, out var e); scene = e.scene; break; }
                    case ObjectChangeKind.ChangeGameObjectParent: { stream.GetChangeGameObjectParentEvent(i, out var e); scene = e.newScene; break; }
                    case ObjectChangeKind.ChangeGameObjectOrComponentProperties: { stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var e); scene = e.scene; break; }
                    case ObjectChangeKind.DestroyGameObjectHierarchy: { stream.GetDestroyGameObjectHierarchyEvent(i, out var e); scene = e.scene; break; }
                    default: continue;
                }
                if (scene.IsValid() && !EditorSceneManager.IsPreviewScene(scene)) changedMeanwhile = true;
            }
        }

        string NotWritten(string why) => $"'{file}' was not written: {why}";

        void End(string line, UiState state = UiState.Error)
        {
            Line = line;
            State = state;
        }

        /// <summary>The blocks, then each mesh's shift with the points its import must have after it, a mesh a step.</summary>
        internal IEnumerator<float> Checking()
        {
            if (Over) yield break;
            // From here on the meshes and the instances read are watched: the editor runs between the steps.
            changedMeanwhile = false;
            Watch(true);
            if (target.blockedBy != null)
            {
                End(target.blockedBy);
                yield break;
            }
            // A part's pivot is in its own space: measured against its own size.
            var size = part != null ? target.nodes.FirstOrDefault(n => n.model == part && n.shaped)?.bounds ?? target.bounds : target.bounds;
            if (PivotMove.IsNoMove(pivot, size))
                End("The pivot is where it was: nothing to write", UiState.NotRun);
            else if (part != null)
            {
                string refused = PivotMove.StageBlock() ?? PivotMove.UnsavedBlock(target) ?? PivotMove.PlanPart(target, part, pivot, plan);
                if (refused != null) End(refused);
            }
            else
            {
                // The pivot is placed on the instance; the file takes it where it falls in the model's space.
                inModel = target.modelFromShown.MultiplyPoint3x4(pivot);
                string refused = PivotMove.StageBlock() ?? PivotMove.UnsavedBlock(target);
                if (refused == null && moving != null) refused = PivotMove.PlanPart(target, moving, inModel, plan);
                else if (refused == null)
                {
                    yield return 0.05f;
                    using var shifts = PivotMove.PlanningShifts(target, inModel, plan, why => refused = why);
                    while (shifts.MoveNext()) yield return 0.05f + 0.95f * shifts.Current;
                }
                if (refused != null) End(refused);
            }
        }

        /// <summary>The instances in the open scenes and the prefab assets, read in steps; yields the share done.</summary>
        internal IEnumerator<float> Scanning()
        {
            if (Over) yield break;
            if (!watching)
            {
                changedMeanwhile = false;
                Watch(true);
            }
            consumers = moving != null
                ? PivotConsumers.BeginPart(target.model, target.fbxPath, moving, part != null ? pivot : inModel, PivotMove.Carried(moving), target.reference)
                : PivotConsumers.Begin(target.model, target.fbxPath, inModel, target.reference);
            var steps = consumers.Scanning();
            while (steps.MoveNext()) yield return steps.Current;
            if (!consumers.Refused)
            {
                // A collision mesh shown by MeshColliders on another node moves with them, not with its node (with
                // the part, for a part's pivot).
                foreach (var pair in consumers.MeshOffsets) PivotMove.Reshift(plan, pair.Key, pair.Value);
                GatherFiles();
                yield break;
            }
            string why = NotWritten(string.Join("; ", consumers.RefusalLines()));
            UvtLog.Error(LogPrefix + why + ".");
            End(why);
        }

        /// <summary>
        /// The FBX written and imported in the steps of a job's sliced stage (the meshes read,
        /// the FBX loaded and edited on a worker while the editor draws, the trial imports a step each:
        /// <see cref="FbxChannelWrite.WriteSteps"/>), and the instances kept in place in the same step as the save and its
        /// import, so nothing can change between the two. An object of an open scene changed before that last step stops
        /// the write, the file as it was; a job stopped before it (Cancel) leaves the file as it was too.
        /// </summary>
        internal IEnumerator<float> Writing()
        {
            if (Over)
            {
                Watch(false);
                yield break;
            }
            if (changedMeanwhile)
            {
                Watch(false);
                End(NotWritten("something in the scene or the project changed while its instances were read. Press the button again"), UiState.Warning);
                yield break;
            }
            // Kept by a worker's stage before this in a job; at once otherwise.
            KeepFiles(System.Threading.CancellationToken.None);
            // While the file is written the instances read stay watched, the assets too, but for the write's own
            // temporary copies, whose imports do not count.
            writingFile = true;
            var bindings = FbxExport.CaptureSceneMeshReferences(target.fbxPath, Array.Empty<MeshEntry>());
            var run = new FbxChannelWrite.WriteRun();
            Exception failure = null;
            bool stopped = false;
            try
            {
                using var steps = FbxChannelWrite.WriteSteps(target.fbxPath, Array.Empty<MeshEntry>(), FbxExportIntent.None, null, null, plan, null, false, null, run, sliced: true);
                while (true)
                {
                    // Checked before each step up to the save. Once the file is replaced, its import and the
                    // instances' compensation follow in this same step, without a yield: nothing may stop them.
                    if (changedMeanwhile && !run.written)
                    {
                        stopped = true;
                        break;
                    }
                    bool more;
                    try { more = steps.MoveNext(); }
                    catch (Exception ex) when (ex is FbxStructureRefusalException || ex is FbxExport.PostCommitException)
                    {
                        failure = ex;
                        break;
                    }
                    if (!more) break;
                    if (!run.written) yield return steps.Current;
                }
            }
            finally
            {
                Watch(false);
                writingFile = false;
                // Only after the file was replaced: a write stopped before (Cancel, a change meanwhile) leaves the scene's
                // meshes as the user set them. A relink that fails then must not stop the instances being kept in place.
                try { if (run.written) bindings?.Relink(target.fbxPath); }
                catch (Exception ex)
                {
                    UvtLog.Error($"{LogPrefix}'{target.fbxPath}' was written, but relinking the objects that show its meshes failed: {ex.Message}");
                    UvtLog.Verbose(ex.ToString());
                    relinkFailed = true;
                }
            }
            if (stopped)
            {
                End(NotWritten("something in an open scene changed while it was written. Press the button again"), UiState.Warning);
                yield break;
            }
            switch (failure)
            {
                case FbxStructureRefusalException refusal:
                    UvtLog.Error($"{LogPrefix}'{target.fbxPath}' was not written: {refusal.Message}");
                    End(NotWritten(refusal.Message));
                    yield break;
                case FbxExport.PostCommitException late:
                    // The file is replaced; what followed failed. Its meshes are moved from its next import on,
                    // so the objects that show them follow now.
                    UvtLog.Error($"{LogPrefix}{late.Message} '{target.fbxPath}' holds the moved pivot; the objects that show it are kept in place, and the file needs a reimport once the cause is fixed.");
                    UvtLog.Verbose(late.ToString());
                    outcome = FbxWriteOutcome.WrittenUnconfigured;
                    break;
                default:
                    outcome = run.over ? run.outcome : FbxWriteOutcome.NotWritten;
                    break;
            }
            Committed = outcome == FbxWriteOutcome.Written || outcome == FbxWriteOutcome.WrittenUnconfigured;
            if (outcome == FbxWriteOutcome.NotWritten) End($"'{file}' was not written (see the Console)");
            else if (outcome == FbxWriteOutcome.Unchanged) End($"'{file}' did not change", UiState.NotRun);
            // In the same step as the save and its import: the instances follow the file before the editor runs again.
            if (Committed) FinishApplying();
        }

        /// <summary>The instances kept in place, a prefab asset a step, then the scenes; yields the share done.</summary>
        internal IEnumerator<float> Applying()
        {
            if (Over || !Committed) yield break;
            applying ??= consumers.Applying();
            while (true)
            {
                bool more;
                try { more = applying.MoveNext(); }
                catch (Exception ex)
                {
                    Failed(ex);
                    yield break;
                }
                if (!more) break;
                yield return applying.Current;
            }
            Finish();
        }

        /// <summary>
        /// What is left of <see cref="Applying"/>, at once: in the step of <see cref="Writing"/> that replaces the
        /// file, and after a job cancelled past it (its instances must still follow).
        /// </summary>
        internal void FinishApplying()
        {
            var rest = Applying();
            while (rest.MoveNext()) { /* each step does its work */ }
        }

        void Failed(Exception ex)
        {
            string why = $"'{file}' holds the moved pivot, but keeping its instances in place failed: {ex.Message}. Do not move it again: place what moved by hand (scene changes can be undone)";
            UvtLog.Error(LogPrefix + why + ".");
            UvtLog.Verbose(ex.ToString());
            End(why);
        }

        void Finish()
        {
            var (scene, prefabs, added, unsaved) = consumers.Applied;
            string line = (part != null
                    ? $"'{file}': the pivot of '{part.name}' moved by {Moved()}" + Count(plan.nodeMoves.Sum(m => m.kept.Count), "child object", "child objects", "kept in place")
                    : moving != null ? $"'{file}': the model's pivot moved by {Moved()}" + Count(plan.nodeMoves.Sum(m => m.kept.Count), "child object", "child objects", "kept in place, with the pivots of everything in the model")
                    : $"'{file}': the model's pivot moved by {Moved()} in {MeshValidation.Plural(plan.pointShifts.Count, "mesh", "meshes")}")
                + Count(scene, "object", "objects", "in the open scenes set back in place: save the scenes (Ctrl+S)")
                + Count(prefabs, "prefab", "prefabs", "saved with the model in place")
                + Count(added, "added object or collider", "added objects or colliders", "kept in place")
                + Count(consumers.Unpacked, "unpacked object that shows its meshes", "unpacked objects that show its meshes", "moved with them")
                + (leftBehind.Count > 0 ? $"; in {MeshValidation.Plural(leftBehind.Count, "scene that is", "scenes that are")} not open the model's copies, or what was added to them, are shifted by the move: {PivotClosedScenes.Names(leftBehind)}" : "")
                + (ClosedUnread ? "; scenes that are not open were not looked for (the project does not save them as text): copies of the model placed in one are shifted by the move" : "")
                + (unsaved.Count > 0 ? $"; {(unsaved.Count == 1 ? "a prefab that could not be saved, so the model is shifted in it" : "prefabs that could not be saved, so the model is shifted in them")}: {string.Join(", ", unsaved)}" : "")
                + (outcome == FbxWriteOutcome.WrittenUnconfigured ? "; its import failed: reimport it once the cause is fixed (see the Console)" : "")
                + (relinkFailed ? "; some objects may still show the meshes from before the import: reselect the model or reimport it (see the Console)" : "")
                + (consumers.notes.Count > 0 ? "; " + string.Join("; ", consumers.notes) : "");
            if (unsaved.Count > 0) UvtLog.Warn(LogPrefix + line + ".");
            else UvtLog.Info(LogPrefix + line + ".");
            End(line, outcome == FbxWriteOutcome.WrittenUnconfigured || relinkFailed || consumers.Unpacked > 0 || unsaved.Count > 0
                || leftBehind.Count > 0 || ClosedUnread || consumers.notes.Count > 0 ? UiState.Warning : UiState.Ok);
        }

        static string Count(int n, string one, string many, string what) => n > 0 ? $"; {MeshValidation.Plural(n, one, many)} {what}" : "";

        // The move as the tab shows it: metres of the scene along the node's axes.
        string Moved()
        {
            var node = part != null ? target.nodes.FirstOrDefault(n => n.model == part) : null;
            var placed = target.instance != null ? target.instance.localToWorldMatrix * (node?.shown ?? Matrix4x4.identity) : Matrix4x4.identity;
            return PivotMove.Format(PivotMove.ToMetres(pivot, PivotMove.MetresPerUnit(placed))) + " m";
        }
    }
#endif

    internal static class PivotPalette
    {
        /// <summary>The model's bounds in the root's space.</summary>
        internal static readonly Color Bounds = new Color(1f, .8f, .3f, .55f);
        /// <summary>A point of the bounds the pivot can snap to.</summary>
        internal static readonly Color BoundsPoint = new Color(1f, .8f, .3f, .9f);
        /// <summary>The vertices vertex snapping picks from.</summary>
        internal static readonly Color Vertex = new Color(.3f, 1f, .9f, .8f);
        /// <summary>Where the pivot is now.</summary>
        internal static readonly Color Current = new Color(.95f, .95f, .95f, 1f);
        /// <summary>A node of the model's hierarchy: its pivot, and the line to its parent's.</summary>
        internal static readonly Color Node = new Color(.75f, .55f, 1f, .9f);
        /// <summary>Where it moves to, and the line from the current one.</summary>
        internal static readonly Color Pending = new Color(.35f, .75f, 1f, 1f);
        /// <summary>The point a click takes, under the cursor, and the new pivot while it is dragged.</summary>
        internal static readonly Color Hover = new Color(1f, .35f, .25f, 1f);
        /// <summary>The meshes of the rows picked in the tree: where they are in front, what of them the model covers, their edges.</summary>
        internal static readonly Color Picked = new Color(1f, .85f, .15f, .38f);
        internal static readonly Color PickedBehind = new Color(1f, .85f, .15f, .14f);
        internal static readonly Color PickedEdge = new Color(1f, .85f, .15f, .55f);
        /// <summary>A picked element of the mesh (Elements): lit, the others keep their own colours.</summary>
        internal static readonly Color ElementPicked = new Color(1f, .85f, .15f, 1f);
        /// <summary>The tint the element overlay is drawn with: its vertices carry the colours.</summary>
        internal static readonly Color ElementTint = new Color(1f, 1f, 1f, .85f);

        /// <summary>An element's own colour, the same for its key on every LOD: hues spread by the golden angle, never yellow-bright.</summary>
        internal static Color Element(int key)
        {
            float hue = Mathf.Repeat(key * .618034f, 1f);
            return Color.HSVToRGB(hue, .55f, .62f);
        }
    }
}
