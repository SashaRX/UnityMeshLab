// BuildValidator.cs — what LOD Setup checks before a save (its fold Check before Saving).
// Groups issues into NullRefs / Materials / Uv2Readable / Topology; callers
// decide which groups block the save. NullRefs and Materials are fatal —
// FBX export cannot succeed without them. Uv2Readable and Topology are
// surfaced as warnings.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    internal static class BuildValidator
    {
        internal enum IssueGroup
        {
            NullRefs,
            Materials,
            Uv2Readable,
            Topology
        }

        internal class Issue
        {
            public IssueGroup group;
            public string meshName;
            public string detail;
            public GameObject target;
        }

        internal static bool IsBlocker(IssueGroup group)
            => group == IssueGroup.NullRefs || group == IssueGroup.Materials;

        internal static List<Issue> Run(UvToolContext ctx)
        {
            var issues = new List<Issue>();
            if (ctx == null || ctx.MeshEntries == null) return issues;

            foreach (var e in ctx.MeshEntries)
            {
                if (!e.include) continue;
                string label = e.renderer != null ? e.renderer.name : (e.fbxMesh != null ? e.fbxMesh.name : "<unknown>");
                var target = e.renderer != null ? e.renderer.gameObject : null;

                CheckNullRefs(e, label, target, issues);
                CheckMaterials(e, label, target, issues);
                CheckUv2Readable(e, label, target, issues);
                CheckTopology(e, label, target, issues);
            }

            return issues;
        }

        static void CheckNullRefs(MeshEntry e, string label, GameObject target, List<Issue> issues)
        {
            if (e.renderer == null)
            {
                issues.Add(new Issue { group = IssueGroup.NullRefs, meshName = label, detail = "the object or its renderer is gone", target = target });
                return;
            }
            if (e.meshFilter == null || e.meshFilter.sharedMesh == null)
                issues.Add(new Issue { group = IssueGroup.NullRefs, meshName = label, detail = "no mesh", target = target });
            if (e.fbxMesh == null)
                issues.Add(new Issue { group = IssueGroup.NullRefs, meshName = label, detail = "its mesh in the FBX is gone", target = target });
        }

        static void CheckMaterials(MeshEntry e, string label, GameObject target, List<Issue> issues)
        {
            if (e.renderer == null) return;
            var mats = e.renderer.sharedMaterials;
            if (mats == null || mats.Length == 0)
            {
                issues.Add(new Issue { group = IssueGroup.Materials, meshName = label, detail = "no material", target = target });
                return;
            }
            for (int i = 0; i < mats.Length; i++)
            {
                if (mats[i] == null)
                    issues.Add(new Issue { group = IssueGroup.Materials, meshName = label, detail = $"material slot {i} is empty", target = target });
                else if (mats[i].shader == null)
                    issues.Add(new Issue { group = IssueGroup.Materials, meshName = label, detail = $"material '{mats[i].name}' has no shader", target = target });
            }
        }

        static void CheckUv2Readable(MeshEntry e, string label, GameObject target, List<Issue> issues)
        {
            Mesh mesh = e.originalMesh ?? e.fbxMesh;
            if (mesh == null) return;
            // Asked of the mesh's layout, which Unity gives with Read/Write off too.
            if (!mesh.HasVertexAttribute(VertexAttribute.TexCoord1))
                issues.Add(new Issue { group = IssueGroup.Uv2Readable, meshName = label, detail = "no lightmap UVs (UV1)", target = target });
        }

        static void CheckTopology(MeshEntry e, string label, GameObject target, List<Issue> issues)
        {
            Mesh mesh = e.originalMesh ?? e.fbxMesh;
            if (mesh == null) return;
            Mesh readable = null;
            bool isCopy = false;
            try
            {
                // With Read/Write off, a copy from the graphics card: a mesh passed over would count as clean.
                readable = MeshAccess.Readable(mesh, out isCopy);
                CountFaults(readable, label, target, issues);
            }
            catch (System.Exception ex)
            {
                UvtLog.Warn($"[LOD Setup] '{mesh.name}' could not be read: {ex.Message}");
                issues.Add(new Issue
                {
                    group = IssueGroup.Topology, meshName = label, target = target,
                    detail = "not checked: turn on Read/Write in the FBX's import settings",
                });
            }
            finally { if (isCopy && readable != null) Object.DestroyImmediate(readable); }
        }

        // In the words of Cleanup's rows for the same faults.
        static void CountFaults(Mesh mesh, string label, GameObject target, List<Issue> issues)
        {
            void Add(int count, string one, string many)
            {
                if (count > 0)
                    issues.Add(new Issue { group = IssueGroup.Topology, meshName = label, target = target, detail = count == 1 ? "1 " + one : $"{count:N0} {many}" });
            }
            Add(MeshHygieneUtility.CountDegenerateTriangles(mesh), "degenerate tri", "degenerate tris");
            Add(MeshHygieneUtility.CountUnusedVertices(mesh), "unused vertex", "unused vertices");
            Add(Uv0Analyzer.GetFalseSeamVertices(mesh)?.Count ?? 0, "false seam", "false seams");
        }
    }
}
