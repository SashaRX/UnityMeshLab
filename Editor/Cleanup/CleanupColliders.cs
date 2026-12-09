// CleanupColliders: the collider checks of the Cleanup tab and their fixes, apart from the tab:
// collision objects with channels a collider does not read, copies of one collision mesh, and
// collision objects that draw in the game or have no collider.
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class CleanupColliders
    {
        internal struct Issue
        {
            public enum Kind { ExtraAttributes, Duplicate, RendererActive }
            public Kind kind;
            public GameObject gameObject;
            public Mesh mesh;
            public string description;
        }

        /// <summary>Appends the collider issues of the collision objects under <paramref name="root"/>.</summary>
        internal static void Scan(Transform root, List<Issue> issues)
        {
            // Track meshes already checked (avoid duplicates)
            var checkedMeshes = new HashSet<int>();

            // 1. Scan scene children with _COL in name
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
                checkedMeshes.Add(mesh.GetInstanceID());
                CheckColliderMesh(mesh, go.name, go, issues);

                // Check if _COL has active Renderer (should be collision-only)
                var renderer = go.GetComponent<Renderer>();
                bool hasMeshCollider = go.GetComponent<MeshCollider>() != null;
                if (renderer != null && renderer.enabled)
                {
                    issues.Add(new Issue
                    {
                        kind = Issue.Kind.RendererActive,
                        gameObject = go,
                        mesh = mesh,
                        description = $"{go.name}: has active Renderer" +
                            (!hasMeshCollider ? " and no MeshCollider" : "") +
                            " — should be collision-only"
                    });
                }
                else if (!hasMeshCollider && mesh != null)
                {
                    issues.Add(new Issue
                    {
                        kind = Issue.Kind.RendererActive,
                        gameObject = go,
                        mesh = mesh,
                        description = $"{go.name}: no MeshCollider assigned — collision mesh unused"
                    });
                }
            }

            // A collision mesh in the FBX that no scene object uses is not checked for channels:
            // Unity's model import gives every mesh normals (and tangents, and the file's UVs),
            // whatever the file holds, so no save of the FBX can take them away, and a
            // MeshCollider reads only positions and triangles. Only a scene object's mesh can be
            // replaced by a stripped copy (Fix).

            // Check duplicates (scene objects only)
            for (int i = 0; i < colObjects.Count; i++)
            {
                var mfA = colObjects[i].GetComponent<MeshFilter>();
                var meshA = mfA != null ? mfA.sharedMesh : null;
                if (meshA == null) continue;
                for (int j = i + 1; j < colObjects.Count; j++)
                {
                    var mfB = colObjects[j].GetComponent<MeshFilter>();
                    var meshB = mfB != null ? mfB.sharedMesh : null;
                    if (meshB == null) continue;
                    if (MeshHygieneUtility.AreMeshesDuplicate(meshA, meshB))
                    {
                        issues.Add(new Issue
                        {
                            kind = Issue.Kind.Duplicate,
                            gameObject = colObjects[j],
                            mesh = meshB,
                            description = $"{colObjects[j].name}: duplicate of {colObjects[i].name}"
                        });
                    }
                }
            }
        }

        static void CheckColliderMesh(Mesh mesh, string displayName, GameObject go, List<Issue> issues)
        {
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
                    description = $"{displayName}: has {string.Join(", ", extras)} (can strip)"
                });
            }
        }

        /// <summary>Fixes <paramref name="issues"/> in the scene in one Undo group.</summary>
        internal static void Fix(List<Issue> issues)
        {
            using var _undo = MeshHygieneUtility.BeginUndoGroup("Cleanup: Fix Colliders");

            foreach (var issue in issues)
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
                            var tris = issue.mesh.triangles;
                            issue.mesh.Clear();
                            issue.mesh.SetVertices(pos);
                            issue.mesh.SetTriangles(tris, 0);
                            issue.mesh.RecalculateBounds();
                            UvtLog.Info($"Stripped extra attributes from {issue.gameObject.name}");
                        }
                        else
                        {
                            var mf = issue.gameObject.GetComponent<MeshFilter>();
                            var mc = issue.gameObject.GetComponent<MeshCollider>();

                            // Positions and triangles only, read through MeshData whatever the
                            // import's Read/Write flag says: no importer flip, no reimport.
                            Mesh fresh = issue.mesh;
                            if (mf != null && mf.sharedMesh != fresh) mf = null;
                            if (mc != null && mc.sharedMesh != fresh) mc = null;
                            if (fresh != null && (mf != null || mc != null))
                            {
                                var readable = MeshAccess.ReadableCopy(fresh);
                                var clone = new Mesh { name = fresh.name, indexFormat = readable.indexFormat };
                                clone.SetVertices(readable.vertices);
                                clone.SetTriangles(readable.triangles, 0);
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
                        if (issue.gameObject != null)
                        {
                            UvtLog.Info($"Removed duplicate collider: {issue.gameObject.name}");
                            Undo.DestroyObjectImmediate(issue.gameObject);
                        }
                        break;

                    case Issue.Kind.RendererActive:
                        if (issue.gameObject == null) break;

                        // Add MeshCollider if missing
                        var existingMc = issue.gameObject.GetComponent<MeshCollider>();
                        if (existingMc == null && issue.mesh != null)
                        {
                            var mc = Undo.AddComponent<MeshCollider>(issue.gameObject);
                            // A Strip Collider Attributes fix earlier in this pass leaves the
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
                            UvtLog.Info($"Added MeshCollider to {issue.gameObject.name}");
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
