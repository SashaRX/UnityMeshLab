// CleanupTool.MeshDefects.cs — the rows of the Mesh check table that report a mesh defect
// the older rows do not: NaN / Inf values, normals and tangents off unit length, edges that do
// not join two faces, faces wound against their neighbours, faces without area in a UV
// channel, empty submeshes, bone weights, and a mirrored or oddly sized model. The counting is
// MeshDefects', over the arrays CleanupTool.MeshReading.cs reads; this file words the findings and holds the two fixes
// that are safe without the DCC (normals scaled to unit length, empty submeshes removed). The
// rest are only shown: their repair needs a decision a tool cannot make (which side is out,
// how a hole closes, how the UVs unfold).

using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    public partial class CleanupTool
    {
        // One mesh's finding in one of these rows.
        struct DefectEntry
        {
            public MeshEntry entry;
            public int count;     // the row's main number (vertices, faces, edges, submeshes)
            public int extra;     // a second number of the row (open edges, zero tangents, over four influences)
            public string detail; // which streams, channels or what about the placement
            public bool fixable;
        }

        static readonly MeshCheck[] DefectChecks =
        {
            MeshCheck.NonFinite, MeshCheck.Normals, MeshCheck.Edges, MeshCheck.Winding,
            MeshCheck.UvArea, MeshCheck.EmptySubmeshes, MeshCheck.BoneWeights, MeshCheck.Placement,
        };

        static bool IsDefectCheck(MeshCheck check) => check >= MeshCheck.NonFinite;

        // The other rows run on a mesh whose Read/Write is off without a copy, or read the model's file alone.
        static bool ReadsVertices(MeshCheck check)
            => check != MeshCheck.EmptySubmeshes && check != MeshCheck.Placement && check != MeshCheck.FbxFile;

        List<DefectEntry> Defects(MeshCheck check)
        {
            if (!meshReport.defects.TryGetValue(check, out var list))
                meshReport.defects[check] = list = new List<DefectEntry>();
            return list;
        }

        // ── Reading ──

        // The rows that read no vertex, on the mesh as it is (readable or not).
        void CheckMeshShape(MeshEntry e, Mesh mesh, MeshCheck? only)
        {
            if (Runs(only, MeshCheck.EmptySubmeshes))
            {
                int empty = 0;
                for (int s = 0; s < mesh.subMeshCount; s++)
                    if (mesh.GetSubMesh(s).indexCount == 0) empty++;
                if (empty > 0)
                {
                    // An FBX keeps the slots of its nodes: a save refuses the whole file when the model has fewer.
                    bool keepsSlots = MeshHygieneUtility.FromFbx(e);
                    Defects(MeshCheck.EmptySubmeshes).Add(new DefectEntry
                    {
                        entry = e, count = empty,
                        detail = keepsSlots ? KeepsSlots : null,
                        // A mesh with nothing but empty submeshes has no faces to keep; a skinned
                        // one takes no change of its submeshes.
                        fixable = !keepsSlots && empty < mesh.subMeshCount && !UvTransferWorkflow.KeepsFaces(e),
                    });
                }
            }

            if (Runs(only, MeshCheck.Placement))
            {
                var transform = e.renderer != null ? e.renderer.transform : e.meshFilter != null ? e.meshFilter.transform : null;
                var scale = transform != null ? transform.lossyScale : Vector3.one;
                var parts = new List<string>();
                if (MeshDefects.Mirrors(scale)) parts.Add("mirrored scale");
                float size = MeshDefects.Size(mesh.bounds, scale);
                if (MeshDefects.SuspiciousSize(size)) parts.Add("size " + Metres(size));
                if (parts.Count > 0)
                    Defects(MeshCheck.Placement).Add(new DefectEntry { entry = e, count = 1, detail = string.Join(", ", parts) });
            }
        }

        // An empty submesh of an FBX's mesh, whose material slot the file keeps.
        const string KeepsSlots = "kept: the FBX keeps its slots";

        // The bone weights of a mesh that has them, when its copy did not bring them.
        const string NotRead = "not read";

        static string Metres(float size) => size >= 1f
            ? size.ToString("N0", CultureInfo.InvariantCulture) + " m"
            : (size * 1000f).ToString("0.###", CultureInfo.InvariantCulture) + " mm";

        // ── Words ──

        static string DefectRowName(MeshCheck check) => check switch
        {
            MeshCheck.NonFinite => "NaN / Inf",
            MeshCheck.Normals => "Normals, tangents",
            MeshCheck.Edges => "Open, non-manifold",
            MeshCheck.Winding => "Flipped winding",
            MeshCheck.UvArea => "Zero UV area",
            MeshCheck.EmptySubmeshes => "Empty submeshes",
            MeshCheck.BoneWeights => "Bone weights",
            _ => "Scale, size",
        };

        static string DefectRowTooltip(MeshCheck check) => check switch
        {
            MeshCheck.NonFinite => "Vertices with a position, normal, tangent or UV that is NaN or infinite. They break the bounds, the lightmap and culling. Re-export from the DCC.",
            MeshCheck.Normals => "Normals and tangents that are zero or not unit length, and tangent signs other than ±1. They shade wrong and break normal maps.",
            MeshCheck.Edges => "Non-manifold edges (shared by more than two faces): a defect. Open edges (the rim of an open surface: a plane, a card, a wall open at the back) " +
                "are counted apart and are no defect; on a model meant to be closed they show a hole.",
            MeshCheck.Winding => "Faces wound against their neighbours: they face the other way, so they show their back and bake dark. Flip them in the DCC.",
            MeshCheck.UvArea => "Faces with area in 3D and none in the lightmap UV (UV1): they take no lightmap texels and smear the bake. " +
                "Faces collapsed in UV0 alone are counted apart and are no defect: a palette or trim texture maps whole faces to one texel or a line.",
            MeshCheck.EmptySubmeshes => "Submeshes without a single index: their material slot draws nothing and costs a draw call.",
            MeshCheck.BoneWeights => "Vertices whose bone weights do not add up to 1, or with more than 4 influences (Unity's default skin quality drops the rest). "
                + "Skinned meshes are not read in this tab: found only where a Mesh Renderer draws a mesh that has bone weights.",
            _ => $"Objects with a mirrored scale (normals and the bake turn inside out) or a size over {UiNumber.Of(MeshDefects.LargestSize, "N0")} m or under 1 mm (most often the wrong units on import).",
        };

        static string DefectFixTooltip(MeshCheck check) => check switch
        {
            MeshCheck.Normals => "Scales normals and tangents to unit length, gives zero normals their faces' normal and sets tangent signs to ±1, on the model's copies of the meshes; zero tangents stay. Then checks this row again. One Undo step.",
            MeshCheck.EmptySubmeshes => "Removes the empty submeshes and their material slots from the model's copies of the meshes, then checks this row again. One Undo step.",
            _ => "",
        };

        string DefectStatus(MeshCheck check)
        {
            var list = Defects(check);
            int count = list.Sum(d => d.count), extra = list.Sum(d => d.extra);
            switch (check)
            {
                case MeshCheck.NonFinite:
                    return $"{Counted(count, "vertex", "vertices")} ({Streams(list)})";
                case MeshCheck.Normals:
                    return Counted(count, "vertex", "vertices");
                case MeshCheck.Edges:
                {
                    var parts = new List<string>();
                    if (count > 0) parts.Add($"{UiNumber.Count(count)} non-manifold");
                    if (extra > 0) parts.Add($"{UiNumber.Count(extra)} open");
                    return string.Join(", ", parts);
                }
                case MeshCheck.Winding:
                    return Counted(count, "face", "faces");
                case MeshCheck.UvArea:
                {
                    var parts = new List<string>();
                    if (count > 0) parts.Add(Counted(count, "face", "faces") + " in the lightmap UV");
                    if (extra > 0) parts.Add($"{UiNumber.Count(extra)} in UV0 alone");
                    return string.Join(", ", parts);
                }
                case MeshCheck.EmptySubmeshes:
                    return $"{UiNumber.Count(count)} in {Meshes(list.Count)}";
                case MeshCheck.BoneWeights:
                {
                    var parts = new List<string>();
                    if (count > 0) parts.Add($"{UiNumber.Count(count)} not summing to 1");
                    if (extra > 0) parts.Add($"{UiNumber.Count(extra)} over 4");
                    int unread = list.Count(d => d.detail == NotRead);
                    if (unread > 0) parts.Add($"{unread} not read (Read/Write off)");
                    return string.Join(", ", parts);
                }
                default:
                    return Counted(list.Count, "object", "objects");
            }
        }

        static string Streams(List<DefectEntry> list)
            => string.Join(", ", list.Where(d => !string.IsNullOrEmpty(d.detail)).SelectMany(d => d.detail.Split(new[] { ", " }, System.StringSplitOptions.None))
                .Select(part => part.Split(' ')[0]).Distinct());

        // Below the table: what a row found that its status line cannot hold.
        void DrawDefectNotes()
        {
            if (StateOf(MeshCheck.EmptySubmeshes) != CheckState.NotChecked)
            {
                var kept = Defects(MeshCheck.EmptySubmeshes).Where(d => d.detail == KeepsSlots).ToList();
                if (kept.Count > 0)
                    UiStatus.Message(UiState.Warning, $"{Counted(kept.Sum(d => d.count), "empty submesh", "empty submeshes")} on {MeshNames(kept.Select(d => d.entry))} "
                        + "stay: an FBX keeps the material slots of its objects, and a save refuses a model with fewer. "
                        + "Take the material without faces off the object in the 3D program and export the model again.");
            }
            if (StateOf(MeshCheck.Normals) != CheckState.NotChecked)
            {
                int zero = Defects(MeshCheck.Normals).Sum(d => d.extra);
                if (zero > 0)
                    UiStatus.Message(UiState.Warning, $"{UiNumber.Count(zero)} zero tangent(s) stay: a tangent comes from the UVs the normal map was baked on. "
                        + "Press Recalculate Tangents under Recalculate / Optimize below, or export the model again with tangents.");
            }
        }

        static string EntryName(MeshEntry e) => e.renderer != null ? e.renderer.name : e.fbxMesh != null ? e.fbxMesh.name : "?";

        // ── Fixes ──

        IEnumerator<float> FixMeshNormals()
            => EditMeshes("Cleanup: Fix Normals", Defects(MeshCheck.Normals).Where(d => d.fixable), d => d.entry, (_, mesh) => FixNormals(mesh),
                RowTouches(MeshCheck.Normals), (meshes, vertices) => UvtLog.Info($"Fixed normals of {vertices} vertex(es) across {meshes} mesh(es)."));

        static MeshChange FixNormals(Mesh mesh)
        {
            var normals = mesh.HasVertexAttribute(VertexAttribute.Normal) ? mesh.normals : null;
            var tangents = mesh.HasVertexAttribute(VertexAttribute.Tangent) ? mesh.tangents : null;
            int changed = MeshDefects.FixNormals(mesh.vertices, MeshValidation.Triangles(mesh), normals, tangents);
            if (changed == 0) return null;
            if (normals != null) mesh.normals = normals;
            if (tangents != null) mesh.tangents = tangents;
            return new MeshChange(changed, $"[Cleanup] {mesh.name}: fixed the normals or tangents of {changed} vertex(es)");
        }

        IEnumerator<float> FixMeshEmptySubmeshes()
            => EditMeshes("Cleanup: Remove Empty Submeshes", Defects(MeshCheck.EmptySubmeshes).Where(d => d.fixable), d => d.entry,
                (found, mesh) => RemoveEmptySubmeshes(found.entry.renderer, mesh), RowTouches(MeshCheck.EmptySubmeshes),
                (_, removed) => UvtLog.Info($"Removed {removed} empty submesh(es)."));

        static MeshChange RemoveEmptySubmeshes(Renderer renderer, Mesh mesh)
        {
            int before = mesh.subMeshCount;
            var kept = DropEmptySubmeshes(mesh);
            int removed = before - kept.Count;
            return removed == 0 ? null : new MeshChange(removed, $"[Cleanup] {mesh.name}: removed {removed} empty submesh(es)",
                () => DropMaterialSlots(renderer, kept, before));
        }

        // Drops the submeshes without an index, and the renderer's material slots that drew
        // them; the others keep their order, indices and topology. Returns how many went.
        internal static int RemoveEmptySubmeshes(Mesh mesh, Renderer renderer)
        {
            int before = mesh.subMeshCount;
            var kept = DropEmptySubmeshes(mesh);
            if (kept.Count < before) DropMaterialSlots(renderer, kept, before);
            return before - kept.Count;
        }

        // The mesh's half: the numbers its submeshes that stay had before. A mesh of empty ones alone stays as it is.
        static List<int> DropEmptySubmeshes(Mesh mesh)
        {
            var all = Enumerable.Range(0, mesh.subMeshCount).ToList();
            var keep = all.Where(s => mesh.GetSubMesh(s).indexCount > 0).ToList();
            if (keep.Count == 0 || keep.Count == all.Count) return all;

            // Without the base vertex: SetIndices below adds it again.
            var indices = keep.Select(s => mesh.GetIndices(s, false)).ToList();
            var topology = keep.Select(s => mesh.GetTopology(s)).ToList();
            var baseVertex = keep.Select(s => mesh.GetBaseVertex(s)).ToList();
            var bounds = mesh.bounds;
            mesh.subMeshCount = keep.Count;
            for (int i = 0; i < keep.Count; i++)
                mesh.SetIndices(indices[i], topology[i], i, false, (int)baseVertex[i]);
            mesh.bounds = bounds;
            EditorUtility.SetDirty(mesh);
            return keep;
        }

        // The renderer's half: before, the number of submeshes the mesh had.
        static void DropMaterialSlots(Renderer renderer, List<int> kept, int before)
        {
            if (renderer == null) return;
            // Slots past the old submeshes are drawn over the last one: they stay with it, and
            // go with it when it is the one removed (kept, they would draw over another).
            bool overflowStays = kept.Contains(before - 1);
            var materials = renderer.sharedMaterials;
            var remaining = materials.Where((_, s) => s >= before ? overflowStays : kept.Contains(s)).ToArray();
            if (remaining.Length == materials.Length) return;
            Undo.RecordObject(renderer, "Remove Empty Submeshes");
            renderer.sharedMaterials = remaining;
            MeshHygieneUtility.RecordOverride(renderer);
        }
    }
}
