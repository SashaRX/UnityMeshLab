// CleanupColliders: the collider checks of the Cleanup tab and their fixes, apart from the tab:
// collision objects with channels a collider does not read, copies of one collision mesh, and
// collision objects that draw in the game or have no collider.
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    internal static class CleanupColliders
    {
        internal struct Issue : ICleanupFinding
        {
            public enum Kind { ExtraAttributes, Duplicate, RendererActive }
            public Kind kind;
            public GameObject gameObject;
            public Mesh mesh;
            /// <summary>The root of the model checked: a collider anywhere in it may use the mesh.</summary>
            public Transform model;
            /// <summary>Of two copies of one collision mesh, the object that stays.</summary>
            public GameObject kept;
            public string description;
            /// <summary>What Fix does about it; null when no fix exists (<see cref="ICleanupFinding.Repair"/>).</summary>
            public string repair;

            public string Description => description;
            public string Key => kind + ":" + CleanupFindings.KeyOf(gameObject);
            public string Repair => repair;
            public bool LeftOut { get; set; }
        }

        /// <summary>Appends the collider issues of the collision objects under <paramref name="root"/>.</summary>
        internal static void Scan(Transform root, List<Issue> issues)
        {
            // Scene children with _COL in name
            var colliders = MeshColliders(root);
            var colObjects = MeshHygieneUtility.FindCollisionObjects(root);
            foreach (var go in colObjects)
            {
                var mf = go.GetComponent<MeshFilter>();
                Mesh mesh = mf != null ? mf.sharedMesh : null;
                if (mesh == null)
                {
                    var mc = go.GetComponent<MeshCollider>();
                    mesh = mc != null ? mc.sharedMesh : null;
                }
                if (mesh == null) continue;
                CheckColliderMesh(mesh, go, root, issues);

                // Check if _COL has active Renderer (should be collision-only)
                var renderer = go.GetComponent<Renderer>();
                bool collides = go.GetComponent<Collider>() != null || Collides(colliders, go.transform, mesh);
                string adds = IsHull(go) ? "adds a convex MeshCollider" : "adds a MeshCollider";
                if (renderer != null && renderer.enabled)
                {
                    issues.Add(new Issue
                    {
                        kind = Issue.Kind.RendererActive,
                        gameObject = go,
                        mesh = mesh,
                        model = root,
                        description = $"{go.name}: a collision mesh that is drawn in the game" + (!collides ? ", and no collider uses it" : ""),
                        repair = "turns its renderer off" + (!collides ? " and " + adds : ""),
                    });
                }
                else if (!collides)
                {
                    issues.Add(new Issue
                    {
                        kind = Issue.Kind.RendererActive,
                        gameObject = go,
                        mesh = mesh,
                        model = root,
                        description = $"{go.name}: a collision mesh no collider uses",
                        repair = adds,
                    });
                }
            }

            ScanCopies(root, colObjects, issues);
        }

        // One collision mesh on several objects at one place. The same mesh at another place is no copy: a post's
        // collision on the left and on the right is one mesh of the file on two objects. Each copy is one finding,
        // against the object that stays: the one with a collider, else the first.
        static void ScanCopies(Transform root, List<GameObject> colObjects, List<Issue> issues)
        {
            foreach (var same in CopySets(colObjects))
            {
                var first = same[0];
                // One that collides now, before one on an object turned off.
                var kept = same.Find(go => go.activeInHierarchy && go.GetComponent<Collider>() != null)
                    ?? same.Find(go => go.GetComponent<Collider>() != null) ?? first;
                foreach (var copy in same)
                {
                    if (copy == kept) continue;
                    // What else hangs on the copy would go with it.
                    bool more = CarriesMore(copy);
                    issues.Add(new Issue
                    {
                        kind = Issue.Kind.Duplicate,
                        gameObject = copy,
                        mesh = MeshOf(copy),
                        model = root,
                        kept = kept,
                        description = $"{copy.name}: the same collision mesh as {kept.name}, in the same place"
                            + (more ? "; objects or components of its own are on it" : ""),
                        repair = more ? null : "deletes it",
                    });
                }
            }
        }

        // The objects that are copies of each other, in the order they stand in, the sets in the order of their first object.
        // Only meshes with the same counts are compared.
        static IEnumerable<List<GameObject>> CopySets(List<GameObject> colObjects)
        {
            var nodes = colObjects.Where(go => MeshOf(go) != null).Select((go, i) => new CollisionNode(go, MeshOf(go), i)).ToList();
            var sets = new List<List<CollisionNode>>();
            foreach (var alike in nodes.GroupBy(n => n.Counts).Select(g => g.ToList()))
                for (int i = 0; i < alike.Count; i++)
                {
                    if (alike[i].Taken) continue;
                    var same = new List<CollisionNode> { alike[i] };
                    for (int j = i + 1; j < alike.Count; j++)
                        if (!alike[j].Taken && alike[i].HasCopy(alike[j])) same.Add(alike[j]);
                    foreach (var node in same) node.Taken = true;
                    if (same.Count > 1) sets.Add(same);
                }
            return sets.OrderBy(set => set[0].Index).Select(set => set.Select(n => n.Object).ToList());
        }

        // A collision object as the search for copies compares it first, read once: the full test of two placements and two
        // meshes is a dozen calls into the engine, and a level of a thousand collision meshes has half a million pairs.
        sealed class CollisionNode
        {
            internal readonly GameObject Object;
            internal readonly int Index;
            /// <summary>What two meshes of one shape have in common: the vertices, the submeshes, the indices of them all.</summary>
            internal readonly (int, int, long) Counts;
            internal bool Taken { get; set; }

            readonly Mesh mesh;
            // The middle of the mesh in the world, and how far from it that of a copy may be. That is more than the tolerances
            // of LodHierarchy.AtPlacement and AreMeshesDuplicate come to for a mesh of this size, this far from its pivot, and
            // more than the rounding of coordinates this far from the origin.
            readonly Vector3 middle;
            readonly float reach;

            internal CollisionNode(GameObject go, Mesh mesh, int index)
            {
                Object = go;
                Index = index;
                this.mesh = mesh;
                Counts = (mesh.vertexCount, mesh.subMeshCount, Enumerable.Range(0, mesh.subMeshCount).Sum(s => (long)mesh.GetIndexCount(s)));
                var box = mesh.bounds;
                var toWorld = go.transform.localToWorldMatrix;
                middle = toWorld.MultiplyPoint3x4(box.center);
                float scale = Mathf.Sqrt(toWorld.GetColumn(0).sqrMagnitude + toWorld.GetColumn(1).sqrMagnitude + toWorld.GetColumn(2).sqrMagnitude);
                reach = 1e-3f + 1e-3f * scale * (box.center.magnitude + box.size.magnitude) + 1e-5f * middle.magnitude;
            }

            // Compared this way round, a NaN is left to the full test.
            internal bool HasCopy(CollisionNode other) => !((other.middle - middle).sqrMagnitude > reach * reach)
                && LodHierarchy.AtPlacement(Object.transform, other.Object.transform)
                && MeshHygieneUtility.AreMeshesDuplicate(mesh, other.mesh);
        }

        static Mesh MeshOf(GameObject go) => go.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;

        // Children, or a component that is neither the mesh, its renderer nor a collider.
        static bool CarriesMore(GameObject go) => go.transform.childCount > 0
            || go.GetComponents<Component>().Any(c => !(c is Transform || c is MeshFilter || c is Renderer || c is Collider));

        static bool IsHull(GameObject go) => MeshNaming.ParseTags(go.name).Hull >= 0;

        static ILookup<Mesh, MeshCollider> MeshColliders(Transform root)
            => root.GetComponentsInChildren<MeshCollider>(true).Where(c => c.sharedMesh != null).ToLookup(c => c.sharedMesh);

        // Whether one of the model's colliders is this node's mesh where the node stands, on whatever object it is. A
        // collision node needs no collider when it has one (a box in place of its mesh too) or when this holds: the model's
        // root often has the mesh, and one more on the node would collide twice. The mesh alone does not tell: two nodes at
        // two places may share it, and each needs its own.
        static bool Collides(ILookup<Mesh, MeshCollider> colliders, Transform node, Mesh mesh, GameObject except = null)
            => colliders[mesh].Any(c => c.gameObject != except && LodHierarchy.AtPlacement(node, c.transform));

        // The channels of a mesh of a model file are no finding: Unity's import gives every mesh normals (and
        // tangents, and the file's UVs) whatever the file holds, so no save can take them away, and a stripped copy in
        // the scene is gone with the next load of the file. A collider reads only positions and triangles.
        static void CheckColliderMesh(Mesh mesh, GameObject go, Transform root, List<Issue> issues)
        {
            string path = AssetDatabase.GetAssetPath(mesh);
            if (!string.IsNullOrEmpty(path) && AssetImporter.GetAtPath(path) is ModelImporter) return;
            bool hasNormals  = mesh.HasVertexAttribute(VertexAttribute.Normal);
            bool hasTangents = mesh.HasVertexAttribute(VertexAttribute.Tangent);
            bool hasColors   = mesh.HasVertexAttribute(VertexAttribute.Color);
            bool hasUvs      = mesh.HasVertexAttribute(VertexAttribute.TexCoord0);

            if (hasNormals || hasTangents || hasColors || hasUvs)
            {
                var extras = new List<string>();
                if (hasNormals) extras.Add("normals");
                if (hasTangents) extras.Add("tangents");
                if (hasColors) extras.Add("colors");
                if (hasUvs) extras.Add("UVs");

                issues.Add(new Issue
                {
                    kind = Issue.Kind.ExtraAttributes,
                    gameObject = go,
                    mesh = mesh,
                    model = root,
                    description = $"{go.name}: has {string.Join(", ", extras)}, which no collider reads",
                    repair = "takes them off the mesh",
                });
            }
        }

        // Judged as the model stands now, after the fixes before it: the copy goes only while the other object is there
        // and the place keeps a collider if it has one.
        static bool CopyMayGo(Issue issue)
        {
            var copy = issue.gameObject;
            string because = null;
            if (issue.kept == null) because = "the object it copies is gone";
            else if (CarriesMore(copy)) because = "objects or components of its own are on it";
            else if (copy.GetComponent<Collider>() != null && issue.kept.GetComponent<Collider>() == null
                && !Collides(MeshColliders(ModelOf(issue)), copy.transform, MeshOf(copy), except: copy))
                because = "it holds the only collider there";
            if (because != null) UvtLog.Warn($"[Cleanup] '{copy.name}' is left: {because}.");
            return because == null;
        }

        static Transform ModelOf(Issue issue) => issue.model != null ? issue.model : issue.gameObject.transform;

        /// <summary>Fixes <paramref name="issues"/> in the scene in one Undo group.</summary>
        internal static void Fix(List<Issue> issues)
        {
            using var _undo = MeshHygieneUtility.BeginUndoGroup("Cleanup: Fix Colliders");

            // A drawn collision mesh is hidden first: the channels of a mesh that is drawn are left alone. An object whose
            // finding came with one fixed before it may be gone.
            foreach (var issue in issues.Where(i => i.kind == Issue.Kind.RendererActive && i.gameObject != null)) CollideAndHide(issue);
            Strip(issues.Where(i => i.kind == Issue.Kind.ExtraAttributes && i.gameObject != null && i.mesh != null).ToList());
            foreach (var issue in issues.Where(i => i.kind == Issue.Kind.Duplicate))
            {
                if (issue.gameObject == null || !CopyMayGo(issue)) continue;
                UvtLog.Info($"Removed duplicate collider: {issue.gameObject.name}");
                Undo.DestroyObjectImmediate(issue.gameObject);
            }
        }

        // Turns the renderer of a collision object off, and gives the object a collider where none of the model has its mesh there.
        static void CollideAndHide(Issue issue)
        {
            // A fix before this one may have given it one.
            if (issue.mesh != null && issue.gameObject.GetComponent<Collider>() == null
                && !Collides(MeshColliders(ModelOf(issue)), issue.gameObject.transform, issue.mesh))
            {
                var mc = Undo.AddComponent<MeshCollider>(issue.gameObject);
                // A hull of a convex decomposition: as a plain mesh it could not collide on a moving Rigidbody.
                if (IsHull(issue.gameObject)) mc.convex = true;
                // A Strip Collider Attributes fix before this one leaves the
                // cleaned working copy on the MeshFilter; the collider takes that
                // copy, and a scene save puts the imported mesh back on both.
                var filter = issue.gameObject.GetComponent<MeshFilter>();
                var colliderMesh = filter != null && filter.sharedMesh != null ? filter.sharedMesh : issue.mesh;
                // The issue may already name that copy: the file's mesh is then the
                // one the registry holds for it.
                var fileMesh = filter != null && SceneEditRegistry.TryGetImported(filter, colliderMesh, out var imported) ? imported : issue.mesh;
                if (colliderMesh != fileMesh) FbxSceneSaveGuard.TrackCollider(mc, fileMesh, colliderMesh);
                mc.sharedMesh = colliderMesh;
                MeshHygieneUtility.RecordOverride(mc);
                UvtLog.Info($"Added {(mc.convex ? "convex MeshCollider" : "MeshCollider")} to {issue.gameObject.name}");
            }

            var renderer = issue.gameObject.GetComponent<Renderer>();
            if (renderer != null && renderer.enabled)
            {
                Undo.RecordObject(renderer, "Disable COL Renderer");
                renderer.enabled = false;
                MeshHygieneUtility.RecordOverride(renderer);
                UvtLog.Info($"Disabled Renderer on {issue.gameObject.name}");
            }
        }

        const string StripUndo = "Strip Collider Attributes";

        // Takes the channels no collider reads off the meshes of these findings, off each once however many objects have it.
        static void Strip(List<Issue> issues)
        {
            if (issues.Count == 0) return;
            var users = new MeshUsers();
            foreach (var sharing in issues.GroupBy(i => i.mesh))
            {
                var mesh = sharing.Key;
                var taken = sharing.Select(i => i.gameObject).Where(go => !Draws(go, mesh)).ToList();
                foreach (var issue in sharing.Where(i => Draws(i.gameObject, mesh))) UvtLog.Warn($"Skipping {mesh.name} on {issue.gameObject.name} — it is drawn there.");
                if (taken.Count == 0) continue;

                foreach (var filter in Showing(taken, mesh)) users.Moved(filter, mesh, null);
                // In the mesh itself only when these objects alone have it. An asset is not the scene's to change, and an
                // object that is drawn with the mesh, beside this one or anywhere else, needs the channels.
                if (mesh.isReadable && !EditorUtility.IsPersistent(mesh) && !users.Shows(mesh))
                {
                    Undo.RegisterCompleteObjectUndo(mesh, StripUndo);
                    WriteShape(mesh, mesh);
                    VertexChannels.RaiseChanged(mesh);
                }
                else ReplaceByShape(mesh, taken, ModelOf(sharing.First()));
                UvtLog.Info($"Stripped extra attributes from {string.Join(", ", taken.Select(go => go.name))}");
            }
        }

        static List<MeshFilter> Showing(List<GameObject> objects, Mesh mesh)
            => objects.Where(go => MeshOf(go) == mesh).Select(go => go.GetComponent<MeshFilter>()).ToList();

        static bool Draws(GameObject go, Mesh mesh)
            => MeshOf(go) == mesh && go.TryGetComponent(out MeshRenderer renderer) && renderer.enabled;

        // The positions and faces of one mesh alone, a quad as a quad. The vertex layout goes with the vertices: the channels
        // are part of it.
        static void WriteShape(Mesh mesh, Mesh from)
        {
            var positions = from.vertices;
            var faces = SubmeshTopology.Capture(from);
            var triangles = from.triangles;
            mesh.Clear(false);
            mesh.indexFormat = positions.Length > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(positions);
            if (faces != null) faces.Apply(mesh, faces.Triangles);
            else mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
        }

        // One copy without the channels for all these objects, and for the model's colliders that are the mesh where one of
        // them stands: the model's root often has it, and would be left with a mesh no collision object has.
        static void ReplaceByShape(Mesh mesh, List<GameObject> objects, Transform model)
        {
            // Read through MeshData whatever the import's Read/Write flag says: no importer flip, no reimport.
            var readable = MeshAccess.Readable(mesh, out bool isCopy);
            var shape = new Mesh { name = mesh.name };
            try { WriteShape(shape, readable); }
            finally { if (isCopy) Object.DestroyImmediate(readable); }
            // The copy exists only in the scene: Undo takes it away again with the assignments.
            Undo.RegisterCreatedObjectUndo(shape, StripUndo);
            MeshMergeRecords.Carry(mesh, shape);

            foreach (var filter in Showing(objects, mesh))
            {
                Undo.RecordObject(filter, StripUndo);
                var source = SceneEditRegistry.TryGetImported(filter, mesh, out var imported) ? imported : mesh;
                filter.sharedMesh = shape;
                SceneEditRegistry.Register(filter, source, shape);
                MeshHygieneUtility.RecordOverride(filter);
            }
            var own = new HashSet<GameObject>(objects);
            foreach (var collider in MeshColliders(model)[mesh]
                .Where(c => own.Contains(c.gameObject) || objects.Exists(go => LodHierarchy.AtPlacement(go.transform, c.transform))).ToList())
            {
                Undo.RecordObject(collider, StripUndo);
                FbxSceneSaveGuard.TrackCollider(collider, mesh, shape);
                collider.sharedMesh = shape;
                MeshHygieneUtility.RecordOverride(collider);
            }
        }
    }
}
