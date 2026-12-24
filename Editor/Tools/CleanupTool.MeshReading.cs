// CleanupTool.MeshReading.cs — how the Mesh check table reads its meshes. What the wanted rows
// ask of a mesh is copied into plain arrays on the main thread, a mesh a step (MeshArrays), and
// everything counted over the arrays is counted on a worker (MeshFacts): a dense mesh holds the
// editor for the copies alone. A mesh that several objects draw is read and counted once, and
// what was found is filed under each of them, in the order of the model's meshes.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    public partial class CleanupTool
    {
        // So many vertices and indices are copied before a worker counts them: small meshes do not wait for a worker each,
        // and the copies of a large model are never all held at once.
        const int CountedAtOnce = 200000;

        // The meshes copied and not counted yet, and the objects whose findings wait for the count.
        sealed class MeshBatch
        {
            internal readonly List<(MeshArrays arrays, MeshFacts facts)> meshes = new List<(MeshArrays, MeshFacts)>();
            internal readonly List<(MeshEntry entry, MeshFacts facts)> objects = new List<(MeshEntry, MeshFacts)>();
            internal int size;

            internal bool Count(MeshCheck? only, CancellationToken token)
            {
                foreach (var (arrays, facts) in meshes) facts.Count(arrays, only, token);
                return true;
            }
        }

        // The rows' counts over these entries' meshes, yielding the share of total done: half of it is the copying, half the
        // counting.
        IEnumerator<float> CheckMeshesSteps(List<MeshEntry> entries, MeshCheck? only, int total)
        {
            float Share(int read, int filed) => (read + filed) * .5f / total;
            bool asksDeformers = only == null || only == MeshCheck.EmptySubmeshes || only == MeshCheck.Degenerate || only == MeshCheck.Duplicates;
            var known = new Dictionary<Mesh, MeshFacts>();
            var batch = new MeshBatch();
            int done = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                // The rows that may keep a mesh's faces ask its FBX whether it deforms: read on a worker.
                if (asksDeformers)
                    using (var deformers = UvTransferWorkflow.ReadDeformersSteps(entries[i].fbxMesh, Share(i, done)))
                        while (deformers.MoveNext()) yield return deformers.Current;
                ReadMesh(entries[i], only, known, batch);
                yield return Share(i + 1, done);
                if (batch.size < CountedAtOnce && i + 1 < entries.Count) continue;

                var counted = batch;
                batch = new MeshBatch();
                if (counted.meshes.Count > 0)
                    using (var count = UiJob.Wait("Checking meshes", token => counted.Count(only, token), _ => counted.meshes.Clear(), Share(i + 1, done)))
                        while (count.MoveNext()) yield return count.Current;
                foreach (var (entry, facts) in counted.objects)
                {
                    FileFacts(entry, facts);
                    yield return Share(i + 1, done);
                }
                done = i + 1;
                yield return Share(done, done);
            }
        }

        // One entry's own findings, and its mesh copied for the count unless another entry of the run draws it too.
        void ReadMesh(MeshEntry e, MeshCheck? only, Dictionary<Mesh, MeshFacts> known, MeshBatch batch)
        {
            var mesh = e.originalMesh ?? e.fbxMesh;
            if (mesh == null) return;
            CheckMeshShape(e, mesh, only);
            if (only != null && !ReadsVertices(only.Value)) return;
            if (!known.TryGetValue(mesh, out var facts))
            {
                var arrays = ReadArrays(mesh, only);
                if (arrays != null)
                {
                    facts = new MeshFacts(mesh);
                    batch.meshes.Add((arrays, facts));
                    batch.size += arrays.Size;
                }
                known.Add(mesh, facts);
            }
            if (facts != null) batch.objects.Add((e, facts));
        }

        // Null for a mesh that cannot be read, which is then named as such: skipped in silence, it was reported as
        // "No mesh issues found" without any check having read it.
        MeshArrays ReadArrays(Mesh mesh, MeshCheck? only)
        {
            try { return MeshArrays.Of(mesh, only); }
            catch (Exception error)
            {
                meshReport.unreadMeshes.Add(mesh.name);
                UvtLog.Warn($"[Cleanup] '{mesh.name}' could not be read and is not checked: {error.Message}");
                return null;
            }
        }

        // What the count found on an entry's mesh, in the rows' lists.
        void FileFacts(MeshEntry e, MeshFacts facts)
        {
            if (facts.welds)
                meshReport.weldCandidates.Add(new WeldEntry { entry = e, hasBlendShapes = facts.hasBlendShapes });
            if (facts.emptyChannels.Count > 0 || facts.hasZeroColors)
                meshReport.emptyUvEntries.Add(new EmptyUvEntry { entry = e, channels = facts.emptyChannels, hasZeroColors = facts.hasZeroColors });
            if (facts.degenerate > 0 || facts.duplicates > 0)
            {
                bool keepsFaces = UvTransferWorkflow.KeepsFaces(e);
                if (facts.degenerate > 0)
                    meshReport.degenerateEntries.Add(new DegenerateEntry { entry = e, count = facts.degenerate, keepsFaces = keepsFaces });
                if (facts.duplicates > 0)
                    meshReport.duplicateEntries.Add(new DegenerateEntry { entry = e, count = facts.duplicates, keepsFaces = keepsFaces });
            }
            if (facts.unused > 0)
                meshReport.unusedVertEntries.Add(new UnusedVertEntry { entry = e, count = facts.unused, hasBlendShapes = facts.hasBlendShapes });
            foreach (var (check, found) in facts.defects)
            {
                var defect = found;
                defect.entry = e;
                Defects(check).Add(defect);
            }
        }

        static bool Runs(MeshCheck? only, MeshCheck check) => only == null || only == check;

        // ── A mesh as plain arrays ──

        // What one row, or every row for null, reads of a mesh, copied on the main thread; what counts over it touches no
        // Unity object. A stream no wanted row reads, or that the mesh does not have, is null.
        sealed class MeshArrays
        {
            internal readonly Vector3[] positions;
            internal readonly Vector3[] normals;
            internal readonly Vector4[] tangents;
            internal readonly Color[] colors;
            internal readonly List<Vector4>[] uvs = new List<Vector4>[8];
            internal readonly List<(MeshTopology topology, int[] indices)> submeshes = new List<(MeshTopology, int[])>();
            internal readonly byte[] bonesPerVertex;
            internal readonly BoneWeight1[] boneWeights;
            // The search for the vertices the weld would merge, in the mode set when the mesh was read.
            internal readonly Func<Dictionary<int, int>> weldMap;
            int[] triangles;

            // A mesh whose Read/Write is off is read through a readable copy.
            internal static MeshArrays Of(Mesh mesh, MeshCheck? only)
            {
                var readable = MeshAccess.Readable(mesh, out bool isCopy);
                try { return new MeshArrays(readable, only); }
                finally { if (isCopy) UnityEngine.Object.DestroyImmediate(readable); }
            }

            internal MeshArrays(Mesh mesh, MeshCheck? only)
            {
                bool Wants(params MeshCheck[] rows) => only == null || rows.Contains(only.Value);
                positions = mesh.vertices;
                if (Wants(MeshCheck.NonFinite, MeshCheck.Normals))
                {
                    if (mesh.HasVertexAttribute(VertexAttribute.Normal)) normals = mesh.normals;
                    if (mesh.HasVertexAttribute(VertexAttribute.Tangent)) tangents = mesh.tangents;
                }
                if (Wants(MeshCheck.EmptyChannels) && mesh.HasVertexAttribute(VertexAttribute.Color)) colors = mesh.colors;
                if (Wants(MeshCheck.EmptyChannels, MeshCheck.NonFinite, MeshCheck.UvArea))
                    for (int ch = 0; ch < (only == MeshCheck.UvArea ? AreaChannels : uvs.Length); ch++)
                    {
                        if (!mesh.HasVertexAttribute(VertexAttribute.TexCoord0 + ch)) continue;
                        uvs[ch] = new List<Vector4>(positions.Length);
                        mesh.GetUVs(ch, uvs[ch]);
                    }
                if (Wants(MeshCheck.Degenerate, MeshCheck.Duplicates, MeshCheck.Unused, MeshCheck.Normals, MeshCheck.Edges, MeshCheck.Winding, MeshCheck.UvArea))
                    submeshes = MeshHygieneUtility.SubmeshIndices(mesh);
                if (Wants(MeshCheck.BoneWeights) && mesh.HasVertexAttribute(VertexAttribute.BlendWeight))
                {
                    bonesPerVertex = mesh.GetBonesPerVertex().ToArray();
                    boneWeights = mesh.GetAllBoneWeights().ToArray();
                }
                if (Wants(MeshCheck.Weld)) weldMap = Uv0Analyzer.ReadWeldMap(mesh, WeldSettings.Mode);
            }

            internal int Size => positions.Length + submeshes.Sum(s => s.indices.Length);

            // The faces of every submesh that has any, as MeshValidation.Triangles gives them.
            internal int[] Triangles => triangles ??= submeshes.Where(s => MeshFaces.Is(s.topology)).SelectMany(s => s.indices).ToArray();

            // UV0 and the lightmap UV (UV1): the two layouts a texture or the bake reads.
            const int AreaChannels = 2;

            // The faces without area in one of the two; perChannel names how many each has, lightmapFaces UV1's.
            internal bool[] ZeroUvAreaMask(out string perChannel, out int lightmapFaces)
            {
                lightmapFaces = 0;
                var all = new bool[Triangles.Length / 3];
                var parts = new List<string>();
                for (int ch = 0; ch < AreaChannels; ch++)
                {
                    if (uvs[ch] == null) continue;
                    var mask = MeshDefects.ZeroUvAreaFaces(positions, Triangles, uvs[ch].ConvertAll(uv => (Vector2)uv));
                    int n = MeshDefects.CountTrue(mask);
                    if (n == 0) continue;
                    if (ch == 1) lightmapFaces = n;
                    parts.Add($"UV{ch} {UiNumber.Count(n)}");
                    for (int f = 0; f < all.Length; f++) all[f] |= mask[f];
                }
                perChannel = string.Join(", ", parts);
                return all;
            }

            internal (bool[] bad, List<string> streams) NonFiniteVertices() => MeshDefects.NonFiniteVertices(positions, normals, tangents, ch => uvs[ch]);
        }

        // ── What the rows found on it ──

        // The rows' counts over one mesh, the same for every object that draws it.
        sealed class MeshFacts
        {
            internal readonly bool hasBlendShapes;
            // The mesh has bone weights, which the readable copy of a mesh whose Read/Write is off does not carry.
            readonly bool skinned;
            internal readonly List<int> emptyChannels = new List<int>();
            // The defect rows' findings, without the entry they are filed under.
            internal readonly List<(MeshCheck check, DefectEntry found)> defects = new List<(MeshCheck, DefectEntry)>();
            internal bool welds, hasZeroColors;
            internal int degenerate, duplicates, unused;

            internal MeshFacts(Mesh mesh)
            {
                hasBlendShapes = mesh.blendShapeCount > 0;
                skinned = mesh.HasVertexAttribute(VertexAttribute.BlendWeight);
            }

            // On a worker: a row after another, stopping between two when the run is cancelled.
            internal void Count(MeshArrays mesh, MeshCheck? only, CancellationToken token)
            {
                var rows = new (bool runs, Action<MeshArrays> count)[]
                {
                    (Runs(only, MeshCheck.Weld), m => welds = m.weldMap().Count > 0),
                    (Runs(only, MeshCheck.EmptyChannels), CountEmptyChannels),
                    (Runs(only, MeshCheck.Degenerate), m => degenerate = MeshHygieneUtility.CountDegenerateTriangles(m.positions, m.submeshes)),
                    (Runs(only, MeshCheck.Duplicates), m => duplicates = MeshHygieneUtility.CountDuplicateFaces(m.positions, m.submeshes)),
                    (Runs(only, MeshCheck.NonFinite), CountNonFinite),
                    (Runs(only, MeshCheck.Normals), CountNormals),
                    (Runs(only, MeshCheck.Edges) || Runs(only, MeshCheck.Winding), m => CountEdges(m, only)),
                    (Runs(only, MeshCheck.UvArea), CountUvArea),
                    (Runs(only, MeshCheck.BoneWeights), CountBoneWeights),
                    (Runs(only, MeshCheck.Unused), m => unused = MeshDefects.CountTrue(MeshHygieneUtility.UnusedVertexMask(m.positions.Length, m.submeshes))),
                };
                foreach (var (runs, count) in rows)
                {
                    token.ThrowIfCancellationRequested();
                    if (runs) count(mesh);
                }
            }

            void Add(MeshCheck check, DefectEntry found) => defects.Add((check, found));

            void CountEmptyChannels(MeshArrays mesh)
            {
                // All four numbers of a UV are read: a channel may keep its data in z and w alone (a wind phase, a pivot).
                // Exactly zero. A NaN is not: it is the NaN / Inf row's to report, never this one's to take off.
                for (int ch = 0; ch < mesh.uvs.Length; ch++)
                    if (mesh.uvs[ch] != null && mesh.uvs[ch].Count > 0 && mesh.uvs[ch].TrueForAll(uv => uv.Equals(Vector4.zero)))
                        emptyChannels.Add(ch);
                hasZeroColors = mesh.colors != null && mesh.colors.Length > 0 && !Array.Exists(mesh.colors, c => c.r > 0f || c.g > 0f || c.b > 0f || c.a > 0f);
            }

            void CountNonFinite(MeshArrays mesh)
            {
                var (bad, streams) = mesh.NonFiniteVertices();
                int count = MeshDefects.CountTrue(bad);
                if (count > 0) Add(MeshCheck.NonFinite, new DefectEntry { count = count, detail = string.Join(", ", streams) });
            }

            void CountNormals(MeshArrays mesh)
            {
                var found = MeshDefects.NormalFindings(mesh.positions, mesh.Triangles, mesh.normals, mesh.tangents);
                if (found.Count == 0) return;
                var parts = new List<string>();
                if (found.zeroNormals > 0) parts.Add($"{found.zeroNormals} zero normals");
                if (found.unnormalized > 0) parts.Add($"{found.unnormalized} not unit");
                if (found.badTangents > 0) parts.Add($"{found.badTangents} tangents off");
                if (found.zeroTangents > 0) parts.Add($"{found.zeroTangents} zero tangents");
                Add(MeshCheck.Normals, new DefectEntry
                {
                    count = found.Count, extra = found.zeroTangents, detail = string.Join(", ", parts), fixable = found.fixable > 0,
                });
            }

            void CountEdges(MeshArrays mesh, MeshCheck? only)
            {
                var edges = MeshDefects.Edges(mesh.positions, mesh.Triangles);
                if (Runs(only, MeshCheck.Edges) && (edges.nonManifold.Count > 0 || edges.open.Count > 0))
                    Add(MeshCheck.Edges, new DefectEntry { count = edges.nonManifold.Count, extra = edges.open.Count });
                int flipped = edges.FlippedCount;
                if (Runs(only, MeshCheck.Winding) && flipped > 0) Add(MeshCheck.Winding, new DefectEntry { count = flipped });
            }

            void CountUvArea(MeshArrays mesh)
            {
                int count = MeshDefects.CountTrue(mesh.ZeroUvAreaMask(out var perChannel, out int lightmapFaces));
                // The lightmap UV's faces are the error; the faces collapsed in UV0 alone an observation.
                if (count > 0) Add(MeshCheck.UvArea, new DefectEntry { count = lightmapFaces, extra = count - lightmapFaces, detail = perChannel });
            }

            void CountBoneWeights(MeshArrays mesh)
            {
                if (mesh.bonesPerVertex == null)
                {
                    // Bone weights that were not read are unchecked, never OK.
                    if (skinned) Add(MeshCheck.BoneWeights, new DefectEntry { detail = NotRead });
                    return;
                }
                var (unnormalized, over) = MeshDefects.BoneWeights(mesh.bonesPerVertex, mesh.boneWeights);
                int sum = MeshDefects.CountTrue(unnormalized), many = MeshDefects.CountTrue(over);
                if (sum > 0 || many > 0) Add(MeshCheck.BoneWeights, new DefectEntry { count = sum, extra = many });
            }
        }

        // ── What Show draws of it ──

        // One row's problems on a mesh; null for a row whose problems have no place on it.
        static FindingShape ShapeOf(MeshCheck check, MeshArrays mesh)
        {
            var positions = mesh.positions;
            var shape = new FindingShape { positions = positions };
            switch (check)
            {
                case MeshCheck.Degenerate:
                    // Without area a face shows as nothing: its edges and corners are drawn too.
                    FindingGeometry.AddFaces(shape, mesh.Triangles, MeshValidation.DegenerateFaceMask(positions, mesh.Triangles), outline: true);
                    break;
                case MeshCheck.Unused:
                    // The ones the fix removes: a vertex of a line or a point is used, though no face has it.
                    FindingGeometry.AddPoints(shape, MeshHygieneUtility.UnusedVertexMask(positions.Length, mesh.submeshes));
                    break;
                case MeshCheck.Duplicates:
                    foreach (var (topology, indices) in mesh.submeshes)
                        FindingGeometry.AddFaces(shape, indices, MeshHygieneUtility.DuplicateTriangles(topology, indices, positions));
                    break;
                case MeshCheck.Weld:
                    shape.points.AddRange(Uv0Analyzer.WeldVertices(mesh.weldMap()));
                    break;
                case MeshCheck.NonFinite:
                {
                    var (bad, _) = mesh.NonFiniteVertices();
                    // A point that is not a number has no place to draw it at.
                    for (int i = 0; i < bad.Length; i++) bad[i] &= FiniteValues.Finite(positions[i]);
                    FindingGeometry.AddPoints(shape, bad);
                    break;
                }
                case MeshCheck.Normals:
                    FindingGeometry.AddPoints(shape, MeshDefects.NormalFindings(positions, mesh.Triangles, mesh.normals, mesh.tangents).vertices);
                    break;
                case MeshCheck.Edges:
                {
                    var edges = MeshDefects.Edges(positions, mesh.Triangles);
                    foreach (var (a, b) in edges.nonManifold.Concat(edges.open)) { shape.edges.Add(a); shape.edges.Add(b); }
                    break;
                }
                case MeshCheck.Winding:
                    FindingGeometry.AddFaces(shape, mesh.Triangles, MeshDefects.Edges(positions, mesh.Triangles).flipped);
                    break;
                case MeshCheck.UvArea:
                    FindingGeometry.AddFaces(shape, mesh.Triangles, mesh.ZeroUvAreaMask(out _, out _));
                    break;
                case MeshCheck.BoneWeights:
                {
                    if (mesh.bonesPerVertex == null) break;
                    var (unnormalized, over) = MeshDefects.BoneWeights(mesh.bonesPerVertex, mesh.boneWeights);
                    for (int i = 0; i < unnormalized.Length; i++) unnormalized[i] |= over[i];
                    FindingGeometry.AddPoints(shape, unnormalized);
                    break;
                }
                default:
                    return null;
            }
            return shape;
        }
    }
}
