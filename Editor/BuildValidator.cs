// BuildValidator.cs — what LOD Setup checks before a save (its fold Check before Saving).
// Groups issues into NullRefs / Materials / Uv2Readable / Topology; callers
// decide which groups block the save. NullRefs and Materials are fatal —
// FBX export cannot succeed without them. Uv2Readable and Topology are
// surfaced as warnings.

using System.Collections.Generic;
using System.Linq;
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

        /// <summary>The checks that take no time, whatever the meshes hold: all but the mesh faults (<see cref="Steps"/>).</summary>
        internal static List<Issue> Run(UvToolContext ctx)
        {
            var issues = new List<Issue>();
            foreach (var e in Entries(ctx))
            {
                string label = Label(e);
                var target = e.renderer != null ? e.renderer.gameObject : null;
                CheckNullRefs(e, label, target, issues);
                CheckMaterials(e, label, target, issues);
                CheckUv2Readable(e, label, target, issues);
            }
            CheckUnread(ctx, issues);
            return issues;
        }

        /// <summary>Every check into <paramref name="issues"/>: those of <see cref="Run"/>, then the faults of each mesh, a mesh a step.</summary>
        internal static IEnumerator<float> Steps(UvToolContext ctx, List<Issue> issues)
        {
            issues.AddRange(Run(ctx));
            var entries = Entries(ctx);
            for (int i = 0; i < entries.Count; i++)
            {
                yield return (float)i / entries.Count;
                string label = Label(entries[i]);
                UiJob.Doing($"the faces and vertices of '{label}'");
                CheckTopology(entries[i], label, entries[i].renderer != null ? entries[i].renderer.gameObject : null, issues);
            }
        }

        // What a save takes, a mesh not ticked with a new UV2 too, each object once: one shown at several levels has an entry in each.
        static List<MeshEntry> Entries(UvToolContext ctx)
        {
            var seen = new HashSet<Renderer>();
            return ctx?.MeshEntries == null ? new List<MeshEntry>()
                : MeshInstances.SaveTakes(ctx.MeshEntries).Where(e => e.renderer == null || seen.Add(e.renderer)).ToList();
        }

        static string Label(MeshEntry e) => e.renderer != null ? e.renderer.name : e.fbxMesh != null ? e.fbxMesh.name : "<unknown>";

        // An object of a level whose MeshFilter is empty is left out when the model is read, so no entry tells of it.
        static void CheckUnread(UvToolContext ctx, List<Issue> issues)
        {
            if (ctx?.LodGroup == null) return;
            var read = new HashSet<Renderer>(ctx.MeshEntries.Where(e => e?.renderer != null).Select(e => e.renderer));
            foreach (var renderer in ctx.LodGroup.GetLODs().SelectMany(lod => lod.renderers ?? System.Array.Empty<Renderer>()))
                if (renderer != null && read.Add(renderer) && renderer.TryGetComponent(out MeshFilter filter) && filter.sharedMesh == null)
                    issues.Add(new Issue { group = IssueGroup.NullRefs, meshName = renderer.name, detail = "no mesh", target = renderer.gameObject });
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
            // The object's own, not those of a preview that is on: it fills an empty slot, and a save takes it off first.
            var mats = PreviewMaterials.Original(e.renderer, forAssetWrite: true);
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
                issues.Add(new Issue { group = IssueGroup.Uv2Readable, meshName = label, detail = "no lightmap UVs", target = target });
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
                    issues.Add(new Issue { group = IssueGroup.Topology, meshName = label, target = target, detail = count == 1 ? "1 " + one : $"{UiNumber.Count(count)} {many}" });
            }
            Add(MeshHygieneUtility.CountDegenerateTriangles(mesh), "degenerate tri", "degenerate tris");
            Add(MeshHygieneUtility.CountUnusedVertices(mesh), "unused vertex", "unused vertices");
            Add(Uv0Analyzer.GetFalseSeamVertices(mesh)?.Count ?? 0, "false seam", "false seams");
        }
    }
}
