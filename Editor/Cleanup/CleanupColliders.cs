// CleanupColliders: the collider checks of the Cleanup tab and their fixes, apart from the tab:
// collision objects with channels a collider does not read, copies of one collision mesh, and
// collision objects that draw in the game or have no collider.
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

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
                CheckColliderMesh(mesh, go.name, go, issues);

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
            var left = colObjects.Where(go => MeshOf(go) != null).ToList();
            while (left.Count > 1)
            {
                var first = left[0];
                var same = left.Where(go => go == first || (LodHierarchy.OffsetFromRoot(first.transform, go.transform) == null
                    && MeshHygieneUtility.AreMeshesDuplicate(MeshOf(first), MeshOf(go)))).ToList();
                left.RemoveAll(same.Contains);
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

        static Mesh MeshOf(GameObject go) => go.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;

        // Children, or a component that is neither the mesh, its renderer nor a collider.
        static bool CarriesMore(GameObject go) => go.transform.childCount > 0
            || go.GetComponents<Component>().Any(c => !(c is Transform || c is MeshFilter || c is Renderer || c is Collider));

        static bool IsHull(GameObject go) => MeshNaming.ParseTags(go.name).Hull >= 0;

        static List<MeshCollider> MeshColliders(Transform root)
            => root.GetComponentsInChildren<MeshCollider>(true).Where(c => c.sharedMesh != null).ToList();

        // Whether one of the model's colliders is this node's mesh where the node stands, on whatever object it is. A
        // collision node needs no collider when it has one (a box in place of its mesh too) or when this holds: the model's
        // root often has the mesh, and one more on the node would collide twice. The mesh alone does not tell: two nodes at
        // two places may share it, and each needs its own.
        static bool Collides(IEnumerable<MeshCollider> colliders, Transform node, Mesh mesh)
            => colliders.Any(c => c != null && c.sharedMesh == mesh && LodHierarchy.OffsetFromRoot(node, c.transform) == null);

        // The channels of a mesh of a model file are no finding: Unity's import gives every mesh normals (and
        // tangents, and the file's UVs) whatever the file holds, so no save can take them away, and a stripped copy in
        // the scene is gone with the next load of the file. A collider reads only positions and triangles.
        static void CheckColliderMesh(Mesh mesh, string displayName, GameObject go, List<Issue> issues)
        {
            if (AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(mesh)) is ModelImporter) return;
            bool hasNormals  = mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Normal);
            bool hasTangents = mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Tangent);
            bool hasColors   = mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color);
            bool hasUvs      = mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord0);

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
                    description = $"{displayName}: has {string.Join(", ", extras)}, which no collider reads",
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
                && !Collides(MeshColliders(issue.model).Where(c => c.gameObject != copy), copy.transform, issue.mesh))
                because = "it holds the only collider there";
            if (because != null) UvtLog.Warn($"[Cleanup] '{copy.name}' is left: {because}.");
            return because == null;
        }

        /// <summary>Fixes <paramref name="issues"/> in the scene in one Undo group.</summary>
        internal static void Fix(List<Issue> issues)
        {
            using var _undo = MeshHygieneUtility.BeginUndoGroup("Cleanup: Fix Colliders");

            // A drawn collision mesh is hidden first: the channels of a mesh that is drawn are left alone.
            foreach (var issue in issues.OrderBy(i => i.kind == Issue.Kind.RendererActive ? 0 : 1))
            {
                switch (issue.kind)
                {
                    case Issue.Kind.ExtraAttributes:
                        if (issue.mesh == null) break;

                        // Found only on scene objects; nothing to replace without one.
                        if (issue.gameObject == null) break;

                        // Safety: don't strip if mesh is shared with a Renderer (would destroy render data)
                        {
                            bool sharedWithRenderer = false;
                            var mfCheck = issue.gameObject.GetComponent<MeshFilter>();
                            if (mfCheck != null)
                            {
                                var rendCheck = issue.gameObject.GetComponent<MeshRenderer>();
                                if (rendCheck != null && rendCheck.enabled)
                                    sharedWithRenderer = true;
                            }
                            if (!sharedWithRenderer)
                            {
                                // Also check parent/children with same mesh
                                var parentFilters = issue.gameObject.GetComponentsInParent<MeshFilter>(true);
                                foreach (var pf in parentFilters)
                                {
                                    if (pf.gameObject == issue.gameObject) continue;
                                    if (pf.sharedMesh == issue.mesh)
                                    {
                                        var pr = pf.GetComponent<MeshRenderer>();
                                        if (pr != null && pr.enabled) { sharedWithRenderer = true; break; }
                                    }
                                }
                            }
                            if (sharedWithRenderer)
                            {
                                UvtLog.Warn($"Skipping {issue.mesh.name} — mesh is shared with an active Renderer.");
                                break;
                            }
                        }

                        if (issue.mesh.isReadable && !EditorUtility.IsPersistent(issue.mesh))
                        {
                            Undo.RecordObject(issue.mesh, "Strip Collider Attributes");
                            var pos = issue.mesh.vertices;
                            var faces = SubmeshTopology.Capture(issue.mesh);
                            var tris = issue.mesh.triangles;
                            // Without the layout: Clear() alone keeps the channels, and the next check finds them again.
                            issue.mesh.Clear(false);
                            issue.mesh.SetVertices(pos);
                            if (faces != null) faces.Apply(issue.mesh, faces.Triangles);
                            else issue.mesh.SetTriangles(tris, 0);
                            issue.mesh.RecalculateBounds();
                            UvtLog.Info($"Stripped extra attributes from {issue.gameObject.name}");
                        }
                        else
                        {
                            var mf = issue.gameObject.GetComponent<MeshFilter>();
                            var mc = issue.gameObject.GetComponent<MeshCollider>();

                            // Positions and faces only, a quad as a quad, read through MeshData whatever the
                            // import's Read/Write flag says: no importer flip, no reimport.
                            Mesh fresh = issue.mesh;
                            if (mf != null && mf.sharedMesh != fresh) mf = null;
                            if (mc != null && mc.sharedMesh != fresh) mc = null;
                            if (fresh != null && (mf != null || mc != null))
                            {
                                var readable = MeshAccess.ReadableCopy(fresh);
                                var clone = new Mesh { name = fresh.name, indexFormat = readable.indexFormat };
                                clone.SetVertices(readable.vertices);
                                var faces = SubmeshTopology.Capture(readable);
                                if (faces != null) faces.Apply(clone, faces.Triangles);
                                else clone.SetTriangles(readable.triangles, 0);
                                clone.RecalculateBounds();
                                UnityEngine.Object.DestroyImmediate(readable);
                                if (mf != null)
                                {
                                    Undo.RecordObject(mf, "Strip Collider Attributes");
                                    var source = SceneEditRegistry.TryGetImported(mf, mf.sharedMesh, out var imported)
                                        ? imported : mf.sharedMesh;
                                    MeshMergeRecords.Carry(mf.sharedMesh, clone);
                                    mf.sharedMesh = clone;
                                    SceneEditRegistry.Register(mf, source, clone);
                                    PrefabUtility.RecordPrefabInstancePropertyModifications(mf);
                                }
                                if (mc != null)
                                {
                                    Undo.RecordObject(mc, "Strip Collider Attributes");
                                    FbxSceneSaveGuard.TrackCollider(mc, mc.sharedMesh, clone);
                                    mc.sharedMesh = clone;
                                    PrefabUtility.RecordPrefabInstancePropertyModifications(mc);
                                }
                                UvtLog.Info($"Stripped extra attributes from {issue.gameObject.name}");
                            }
                        }
                        break;

                    case Issue.Kind.Duplicate:
                        if (issue.gameObject != null && CopyMayGo(issue))
                        {
                            UvtLog.Info($"Removed duplicate collider: {issue.gameObject.name}");
                            Undo.DestroyObjectImmediate(issue.gameObject);
                        }
                        break;

                    case Issue.Kind.RendererActive:
                        if (issue.gameObject == null) break;

                        // Add a MeshCollider if none of the model has this mesh here: a fix before this one may have given it one
                        var model = issue.model != null ? issue.model : issue.gameObject.transform;
                        if (issue.mesh != null && issue.gameObject.GetComponent<Collider>() == null
                            && !Collides(MeshColliders(model), issue.gameObject.transform, issue.mesh))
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
                            PrefabUtility.RecordPrefabInstancePropertyModifications(mc);
                            UvtLog.Info($"Added {(mc.convex ? "convex MeshCollider" : "MeshCollider")} to {issue.gameObject.name}");
                        }

                        // Disable Renderer
                        var colRenderer = issue.gameObject.GetComponent<Renderer>();
                        if (colRenderer != null && colRenderer.enabled)
                        {
                            Undo.RecordObject(colRenderer, "Disable COL Renderer");
                            colRenderer.enabled = false;
                            UvtLog.Info($"Disabled Renderer on {issue.gameObject.name}");
                        }
                        break;
                }
            }
        }
    }
}
