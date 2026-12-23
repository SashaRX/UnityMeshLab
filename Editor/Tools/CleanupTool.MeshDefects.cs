// CleanupTool.MeshDefects.cs — the rows of the Mesh check table that report a mesh defect
// the older rows do not: NaN / Inf values, normals and tangents off unit length, edges that do
// not join two faces, faces wound against their neighbours, faces without area in a UV
// channel, empty submeshes, bone weights, and a mirrored or oddly sized model. The counting is
// MeshDefects'; this file reads the meshes for it, words the findings and holds the two fixes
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

        // Rows that read no vertex: they run on a mesh whose Read/Write is off without a copy.
        static bool ReadsNoVertices(MeshCheck check) => check == MeshCheck.EmptySubmeshes || check == MeshCheck.Placement;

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
                    Defects(MeshCheck.EmptySubmeshes).Add(new DefectEntry
                    {
                        entry = e, count = empty,
                        // A mesh with nothing but empty submeshes has no faces to keep; a skinned
                        // one's FBX takes no change of its submeshes.
                        fixable = empty < mesh.subMeshCount && !UvTransferWorkflow.KeepsFaces(e),
                    });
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

        // The rows that read the vertices, on a readable mesh (the mesh or its copy).
        const string NotRead = "not read";

        // skinnedSource: the mesh the entry shows has bone weights (mesh may be its readable copy).
        void CheckMeshDefects(MeshEntry e, Mesh mesh, bool skinnedSource, MeshCheck? only)
        {
            if (!DefectChecks.Any(c => !ReadsNoVertices(c) && Runs(only, c))) return;
            var positions = mesh.vertices;
            var triangles = MeshValidation.Triangles(mesh);

            if (Runs(only, MeshCheck.NonFinite))
            {
                var bad = new bool[positions.Length];
                var streams = new List<string>();
                if (MeshDefects.MarkNonFinite(positions, FiniteValues.Finite, bad)) streams.Add("positions");
                if (mesh.HasVertexAttribute(VertexAttribute.Normal) && MeshDefects.MarkNonFinite(mesh.normals, FiniteValues.Finite, bad)) streams.Add("normals");
                if (mesh.HasVertexAttribute(VertexAttribute.Tangent) && MeshDefects.MarkNonFinite(mesh.tangents, FiniteValues.Finite, bad)) streams.Add("tangents");
                var uv = new List<Vector4>();
                for (int ch = 0; ch < 8; ch++)
                {
                    if (!mesh.HasVertexAttribute(VertexAttribute.TexCoord0 + ch)) continue;
                    mesh.GetUVs(ch, uv);
                    if (MeshDefects.MarkNonFinite(uv, FiniteValues.Finite, bad)) streams.Add("UV" + ch);
                }
                int count = MeshDefects.CountTrue(bad);
                if (count > 0)
                    Defects(MeshCheck.NonFinite).Add(new DefectEntry { entry = e, count = count, detail = string.Join(", ", streams) });
            }

            if (Runs(only, MeshCheck.Normals))
            {
                var normals = mesh.HasVertexAttribute(VertexAttribute.Normal) ? mesh.normals : null;
                var tangents = mesh.HasVertexAttribute(VertexAttribute.Tangent) ? mesh.tangents : null;
                var found = MeshDefects.NormalFindings(positions, triangles, normals, tangents);
                if (found.Count > 0)
                {
                    var parts = new List<string>();
                    if (found.zeroNormals > 0) parts.Add($"{found.zeroNormals} zero normals");
                    if (found.unnormalized > 0) parts.Add($"{found.unnormalized} not unit");
                    if (found.badTangents > 0) parts.Add($"{found.badTangents} tangents off");
                    if (found.zeroTangents > 0) parts.Add($"{found.zeroTangents} zero tangents");
                    Defects(MeshCheck.Normals).Add(new DefectEntry
                    {
                        entry = e, count = found.Count, extra = found.zeroTangents,
                        detail = string.Join(", ", parts), fixable = found.fixable > 0,
                    });
                }
            }

            if (Runs(only, MeshCheck.Edges) || Runs(only, MeshCheck.Winding))
            {
                var edges = MeshDefects.Edges(positions, triangles);
                if (Runs(only, MeshCheck.Edges) && (edges.nonManifold.Count > 0 || edges.open.Count > 0))
                    Defects(MeshCheck.Edges).Add(new DefectEntry { entry = e, count = edges.nonManifold.Count, extra = edges.open.Count });
                int flipped = edges.FlippedCount;
                if (Runs(only, MeshCheck.Winding) && flipped > 0)
                    Defects(MeshCheck.Winding).Add(new DefectEntry { entry = e, count = flipped });
            }

            if (Runs(only, MeshCheck.UvArea))
            {
                var faces = ZeroUvAreaMask(mesh, positions, triangles, out var perChannel, out int lightmapFaces);
                int count = MeshDefects.CountTrue(faces);
                // The lightmap UV's faces are the error; the faces collapsed in UV0 alone an observation.
                if (count > 0)
                    Defects(MeshCheck.UvArea).Add(new DefectEntry { entry = e, count = lightmapFaces, extra = count - lightmapFaces, detail = perChannel });
            }

            if (Runs(only, MeshCheck.BoneWeights) && skinnedSource && !mesh.HasVertexAttribute(VertexAttribute.BlendWeight))
            {
                // The readable copy of a Read/Write-off mesh carries no skinning: unchecked, never OK.
                Defects(MeshCheck.BoneWeights).Add(new DefectEntry { entry = e, detail = NotRead });
            }
            else if (Runs(only, MeshCheck.BoneWeights) && mesh.HasVertexAttribute(VertexAttribute.BlendWeight))
            {
                var (unnormalized, over) = MeshDefects.BoneWeights(mesh.GetBonesPerVertex().ToArray(), mesh.GetAllBoneWeights().ToArray());
                int sum = MeshDefects.CountTrue(unnormalized), many = MeshDefects.CountTrue(over);
                if (sum > 0 || many > 0)
                    Defects(MeshCheck.BoneWeights).Add(new DefectEntry { entry = e, count = sum, extra = many });
            }
        }

        // The faces without area in UV0 or the lightmap UV (UV1), the two layouts a texture or
        // the bake reads; perChannel names how many each has, lightmapFaces UV1's.
        static bool[] ZeroUvAreaMask(Mesh mesh, Vector3[] positions, int[] triangles, out string perChannel)
            => ZeroUvAreaMask(mesh, positions, triangles, out perChannel, out _);

        static bool[] ZeroUvAreaMask(Mesh mesh, Vector3[] positions, int[] triangles, out string perChannel, out int lightmapFaces)
        {
            lightmapFaces = 0;
            var all = new bool[triangles.Length / 3];
            var parts = new List<string>();
            var uv = new List<Vector2>();
            for (int ch = 0; ch < 2; ch++)
            {
                if (!mesh.HasVertexAttribute(VertexAttribute.TexCoord0 + ch)) continue;
                mesh.GetUVs(ch, uv);
                var mask = MeshDefects.ZeroUvAreaFaces(positions, triangles, uv);
                int n = MeshDefects.CountTrue(mask);
                if (n == 0) continue;
                if (ch == 1) lightmapFaces = n;
                parts.Add($"UV{ch} {UiNumber.Count(n)}");
                for (int f = 0; f < all.Length; f++) all[f] |= mask[f];
            }
            perChannel = string.Join(", ", parts);
            return all;
        }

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

        // A mesh a step: the job gives the editor its frame between two meshes.
        IEnumerator<float> FixMeshNormals()
        {
            using var _undo = MeshHygieneUtility.BeginSlicedUndo("Cleanup: Fix Normals");
            int meshes = 0, vertices = 0;
            foreach (var d in Defects(MeshCheck.Normals))
            {
                _undo.Pause();
                yield return 0f;
                _undo.Resume();
                if (!d.fixable || !MeshHygieneUtility.PrepareWritable(d.entry, "Fix Normals", out var mesh)) continue;
                var positions = mesh.vertices;
                var triangles = MeshValidation.Triangles(mesh);
                var normals = mesh.HasVertexAttribute(VertexAttribute.Normal) ? mesh.normals : null;
                var tangents = mesh.HasVertexAttribute(VertexAttribute.Tangent) ? mesh.tangents : null;
                int changed = MeshDefects.FixNormals(positions, triangles, normals, tangents);
                if (changed == 0) continue;
                if (normals != null) mesh.normals = normals;
                if (tangents != null) mesh.tangents = tangents;
                EditorUtility.SetDirty(mesh);
                meshes++; vertices += changed;
                UvtLog.Info($"[Cleanup] {mesh.name}: fixed the normals or tangents of {changed} vertex(es)");
            }
            UvtLog.Info($"Fixed normals of {vertices} vertex(es) across {meshes} mesh(es).");
        }

        // A mesh a step: the job gives the editor its frame between two meshes.
        IEnumerator<float> FixMeshEmptySubmeshes()
        {
            using var _undo = MeshHygieneUtility.BeginSlicedUndo("Cleanup: Remove Empty Submeshes");
            int removed = 0;
            foreach (var d in Defects(MeshCheck.EmptySubmeshes))
            {
                _undo.Pause();
                yield return 0f;
                _undo.Resume();
                if (!d.fixable || !MeshHygieneUtility.PrepareWritable(d.entry, "Remove Empty Submeshes", out var mesh)) continue;
                int n = RemoveEmptySubmeshes(mesh, d.entry.renderer);
                if (n == 0) continue;
                removed += n;
                UvtLog.Info($"[Cleanup] {mesh.name}: removed {n} empty submesh(es)");
            }
            UvtLog.Info($"Removed {removed} empty submesh(es).");
        }

        // Drops the submeshes without an index, and the renderer's material slots that drew
        // them; the others keep their order, indices and topology. Returns how many went.
        internal static int RemoveEmptySubmeshes(Mesh mesh, Renderer renderer)
        {
            var keep = new List<int>();
            for (int s = 0; s < mesh.subMeshCount; s++)
                if (mesh.GetSubMesh(s).indexCount > 0) keep.Add(s);
            int removed = mesh.subMeshCount - keep.Count;
            if (removed == 0 || keep.Count == 0) return 0;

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

            if (renderer != null)
            {
                // Slots past the old submeshes are drawn over the last one: they stay with it, and
                // go with it when it is the one removed (kept, they would draw over another).
                int before = keep.Count + removed;
                var kept = new HashSet<int>(keep);
                bool overflowStays = kept.Contains(before - 1);
                var materials = renderer.sharedMaterials;
                var remaining = new List<Material>();
                for (int s = 0; s < materials.Length; s++)
                    if (s >= before ? overflowStays : kept.Contains(s)) remaining.Add(materials[s]);
                if (remaining.Count != materials.Length)
                {
                    Undo.RecordObject(renderer, "Remove Empty Submeshes");
                    renderer.sharedMaterials = remaining.ToArray();
                    if (PrefabUtility.IsPartOfPrefabInstance(renderer))
                        PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
                }
            }
            return removed;
        }

        // ── Show ──

        static FindingShape BuildDefectShape(MeshCheck check, Mesh mesh)
        {
            var positions = mesh.vertices;
            var triangles = MeshValidation.Triangles(mesh);
            var shape = new FindingShape { positions = positions };
            switch (check)
            {
                case MeshCheck.NonFinite:
                {
                    var bad = new bool[positions.Length];
                    if (mesh.HasVertexAttribute(VertexAttribute.Normal)) MeshDefects.MarkNonFinite(mesh.normals, FiniteValues.Finite, bad);
                    if (mesh.HasVertexAttribute(VertexAttribute.Tangent)) MeshDefects.MarkNonFinite(mesh.tangents, FiniteValues.Finite, bad);
                    var uv = new List<Vector4>();
                    for (int ch = 0; ch < 8; ch++)
                    {
                        if (!mesh.HasVertexAttribute(VertexAttribute.TexCoord0 + ch)) continue;
                        mesh.GetUVs(ch, uv);
                        MeshDefects.MarkNonFinite(uv, FiniteValues.Finite, bad);
                    }
                    // A point that is not a number has no place to draw it at.
                    for (int i = 0; i < bad.Length; i++) if (bad[i] && FiniteValues.Finite(positions[i])) shape.points.Add(i);
                    break;
                }
                case MeshCheck.Normals:
                {
                    var normals = mesh.HasVertexAttribute(VertexAttribute.Normal) ? mesh.normals : null;
                    var tangents = mesh.HasVertexAttribute(VertexAttribute.Tangent) ? mesh.tangents : null;
                    var found = MeshDefects.NormalFindings(positions, triangles, normals, tangents);
                    for (int i = 0; i < found.vertices.Length; i++) if (found.vertices[i]) shape.points.Add(i);
                    break;
                }
                case MeshCheck.Edges:
                {
                    var edges = MeshDefects.Edges(positions, triangles);
                    foreach (var (a, b) in edges.nonManifold.Concat(edges.open)) { shape.edges.Add(a); shape.edges.Add(b); }
                    break;
                }
                case MeshCheck.Winding:
                    AddMaskedFaces(shape, triangles, MeshDefects.Edges(positions, triangles).flipped);
                    break;
                case MeshCheck.UvArea:
                    AddMaskedFaces(shape, triangles, ZeroUvAreaMask(mesh, positions, triangles, out _));
                    break;
                case MeshCheck.BoneWeights:
                {
                    if (!mesh.HasVertexAttribute(VertexAttribute.BlendWeight)) break;
                    var (unnormalized, over) = MeshDefects.BoneWeights(mesh.GetBonesPerVertex().ToArray(), mesh.GetAllBoneWeights().ToArray());
                    for (int i = 0; i < unnormalized.Length && i < positions.Length; i++)
                        if (unnormalized[i] || over[i]) shape.points.Add(i);
                    break;
                }
                default:
                    return null;
            }
            return shape;
        }

        static void AddMaskedFaces(FindingShape shape, int[] triangles, bool[] mask)
        {
            for (int f = 0; f < mask.Length; f++)
            {
                if (!mask[f]) continue;
                shape.triangles.Add(triangles[f * 3]); shape.triangles.Add(triangles[f * 3 + 1]); shape.triangles.Add(triangles[f * 3 + 2]);
            }
        }
    }
}
