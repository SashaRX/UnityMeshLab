using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using static SashaRX.MeshLab.FiniteValues;

namespace SashaRX.MeshLab
{
    /// <summary>Renderer correspondence stays independent of the welded scatter geometry. Main-thread capture/write only.</summary>
    internal sealed class FoliageTargetSnapshot : IDisposable
    {
        /// <summary>What a mesh with new normals is named after its source: the copy Apply to Scene leaves in the scene has it too.</summary>
        internal const string ResultSuffix = "_FoliageNormals";

        internal readonly Mesh source, original;
        internal Mesh working, applied;
        internal readonly MeshRenderer renderer;
        internal readonly MeshFilter filter;
        internal readonly Material[] materials;
        internal readonly Matrix4x4 localToCapture, captureToLocal, normalLocalToCapture, normalCaptureToLocal, localToWorld;
        internal readonly Vector3[] localPositions, localNormals, positions, captureNormals;
        internal readonly int[][] indices;
        internal readonly MeshTopology[] topology;
        internal readonly bool[] selectedSubmeshes, selectedVertices, excludedVertices;
        internal readonly int[] selectedIndices;
        readonly Vector2[] uv0;
        readonly Hash128 sourceContent;
        readonly Transform captureRoot;
        volatile bool prepared;
        /// <summary><see cref="PrepareArrays"/> is over: positions, capture normals and the selected vertices can be read.</summary>
        internal bool Prepared => prepared;
        /// <summary>The arrows the 3D view draws on it, once it has drawn any.</summary>
        internal FoliageNormalsPreview.Arrows arrows;

        internal FoliageTargetSnapshot(MeshRenderer renderer, Matrix4x4 worldToCapture, FoliageNormalsSettings settings, CancellationToken token, bool deferArrayProcessing = false,
            Transform captureRoot = null, MeshContents contents = null)
        {
            if (renderer.additionalVertexStreams)
            {
                throw new InvalidOperationException("Additional vertex streams are unsupported for foliage normals. Remove or merge the stream before capture.");
            }

            this.renderer = renderer;
            this.captureRoot = captureRoot;
            filter = renderer.GetComponent<MeshFilter>();
            // A copy an earlier Apply to Scene put there stands for the model's mesh. The window may put its lightmap preview
            // back between two renderers' reads: the plant is read from under it, as the plan of the run and its check do.
            contents ??= new MeshContents();
            source = FoliageLodSelection.ModelMesh(renderer, contents);
            ValidateReadableChannels(source, !source.isReadable, settings.recalculateTangents);
            sourceContent = contents.Of(source);
            materials = FoliageLodSelection.Materials(renderer);
            localToWorld = renderer.localToWorldMatrix;
            localToCapture = captureRoot ? PreviewSpace.LocalToRelatedRoot(renderer.transform, captureRoot) : worldToCapture * localToWorld;
            if (localToCapture.determinant == 0 || !Finite(localToCapture.determinant))
            {
                throw new InvalidOperationException("Singular foliage transform.");
            }

            captureToLocal = localToCapture.inverse;
            normalLocalToCapture = captureToLocal.transpose;
            normalCaptureToLocal = localToCapture.transpose;
            Mesh readable = MeshAccess.Readable(source, out bool owned, preserveVertexLayout: true);
            try
            {
                original = Object.Instantiate(readable);
                original.hideFlags = HideFlags.HideAndDontSave;
                original.name = source.name;
                localPositions = original.vertices;
                localNormals = original.normals;
                uv0 = original.uv;
                if (localNormals.Length != localPositions.Length)
                {
                    throw new InvalidOperationException("Source requires authored normals at every vertex.");
                }

                positions = new Vector3[localPositions.Length];
                captureNormals = new Vector3[positions.Length];
                selectedVertices = new bool[positions.Length];
                excludedVertices = new bool[positions.Length];
                indices = new int[original.subMeshCount][];
                topology = new MeshTopology[indices.Length];
                selectedSubmeshes = new bool[indices.Length];
                int selectedCount = 0;
                for (int s = 0; s < indices.Length; s++)
                {
                    token.ThrowIfCancellationRequested();
                    topology[s] = original.GetTopology(s);
                    indices[s] = original.GetIndices(s);
                    selectedSubmeshes[s] = MeshFaces.Is(topology[s]) && SelectsSubmesh(s, materials, settings);
                    if (selectedSubmeshes[s])
                    {
                        selectedCount = checked(selectedCount + 3 * (int)MeshFaces.TriangleCount(original, s));
                    }
                }
                selectedIndices = new int[selectedCount];
                if (!deferArrayProcessing)
                {
                    PrepareArrays(token);
                }
            }
            catch { if (original) { Object.DestroyImmediate(original); } throw; }
            finally
            {
                if (owned)
                {
                    Object.DestroyImmediate(readable);
                }
            }
        }

        static void ValidateReadableChannels(Mesh source, bool owned, bool recalculateTangents)
        {
            if (source.HasVertexAttribute(VertexAttribute.Normal) &&
                (source.GetVertexAttributeFormat(VertexAttribute.Normal) != VertexAttributeFormat.Float32 || source.GetVertexAttributeDimension(VertexAttribute.Normal) != 3))
            {
                throw new InvalidOperationException("Foliage transfer requires Float32 normals with three components. Packed or nonstandard normal layouts cannot be preserved.");
            }
            if (recalculateTangents && source.HasVertexAttribute(VertexAttribute.Tangent) &&
                (source.GetVertexAttributeFormat(VertexAttribute.Tangent) != VertexAttributeFormat.Float32 || source.GetVertexAttributeDimension(VertexAttribute.Tangent) != 4))
            {
                throw new InvalidOperationException("Tangent regeneration requires Float32 tangents with four components. Disable Recalculate tangents to retain a packed tangent channel.");
            }
            // Raw static capture does not reconstruct deforming channels: refuse rather than strip them.
            if (owned && (source.blendShapeCount > 0 || source.HasVertexAttribute(VertexAttribute.BlendWeight)))
            {
                throw new InvalidOperationException("Unreadable meshes with skin/blend shape channels cannot be preserved; use a static readable mesh.");
            }
        }

        internal static bool SelectsSubmesh(int submesh, Material[] materials, FoliageNormalsSettings settings) =>
            settings.selection == FoliageFaceSelection.AllTriangleSubmeshes ||
            (settings.selection == FoliageFaceSelection.SelectedSubmeshIndices ? Array.IndexOf(settings.submeshes, submesh) >= 0 :
                submesh < materials.Length && Array.IndexOf(settings.materials, materials[submesh]) >= 0);

        // Only immutable arrays/matrices, safe on a worker after main-thread mesh capture.
        internal void PrepareArrays(CancellationToken token)
        {
            TransformVertices(token);
            MarkFaceUsage(token);
            prepared = true;
        }

        void TransformVertices(CancellationToken token)
        {
            for (int i = 0; i < positions.Length; i++)
            {
                if ((i & 4095) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }

                if (!Finite(localPositions[i]) || !MeshGeometry.UsableNormal(localNormals[i]) || Math.Abs(localNormals[i].magnitude - 1) > .01f)
                {
                    throw new InvalidOperationException("Source positions and unit normals must be finite.");
                }

                positions[i] = localToCapture.MultiplyPoint3x4(localPositions[i]);
                captureNormals[i] = MeshGeometry.UnitDirection(normalLocalToCapture.MultiplyVector(localNormals[i]));
                if (!Finite(positions[i]) || !MeshGeometry.UsableNormal(captureNormals[i]))
                {
                    throw new InvalidOperationException("Invalid capture transform.");
                }
            }
        }

        void MarkFaceUsage(CancellationToken token)
        {
            int cursor = 0;
            for (int s = 0; s < indices.Length; s++)
            {
                token.ThrowIfCancellationRequested();
                bool use = selectedSubmeshes[s];
                foreach (int v in indices[s])
                {
                    if (v < 0 || v >= positions.Length)
                    {
                        throw new InvalidOperationException("Source index outside vertex buffer.");
                    }

                    if (use)
                    {
                        selectedVertices[v] = true;
                    }
                    else
                    {
                        excludedVertices[v] = true;
                    }
                }
                if (use)
                {
                    var triangles = MeshFaces.Triangles(indices[s], topology[s]);
                    Array.Copy(triangles, 0, selectedIndices, cursor, triangles.Length);
                    cursor += triangles.Length;
                }
            }
        }

        internal bool IsCurrent(Matrix4x4 worldToCapture) => SamePlacement(worldToCapture) && SameContent(new MeshContents());

        /// <summary>The renderer stands where it stood, shows a mesh and has its materials: asked before any mesh is read.</summary>
        internal bool SamePlacement(Matrix4x4 worldToCapture) => source && renderer && renderer.enabled && renderer.gameObject.activeInHierarchy && filter && filter.sharedMesh &&
            localToWorld == renderer.localToWorldMatrix &&
            localToCapture == (captureRoot ? PreviewSpace.LocalToRelatedRoot(renderer.transform, captureRoot) : worldToCapture * renderer.localToWorldMatrix) && !renderer.additionalVertexStreams && SameMaterials();

        /// <summary>It shows the mesh that was read, and nobody edited it since.</summary>
        internal bool SameContent(MeshContents contents) =>
            FoliageLodSelection.ModelMesh(renderer, contents) == source && contents.Of(source) == sourceContent;

        /// <summary>
        /// The fingerprints of the meshes one check looks at: hundreds of renderers share one mesh, which is hashed once, and
        /// again when it was edited since: a capture lets the editor go on between its renderers.
        /// </summary>
        internal sealed class MeshContents
        {
            readonly Dictionary<Mesh, (Hash128 content, int changes)> known = new Dictionary<Mesh, (Hash128 content, int changes)>();

            internal Hash128 Of(Mesh mesh)
            {
                int changes = EditorUtility.GetDirtyCount(mesh);
                if (known.TryGetValue(mesh, out var kept) && kept.changes == changes) return kept.content;
                var content = ContentFingerprint(mesh);
                known[mesh] = (content, changes);
                return content;
            }
        }

        internal void SetApplied(Mesh mesh)
        {
            FoliageAppliedMeshes.Remember(mesh, source);
            applied = mesh;
        }

        // Editor-only MeshData bypasses Read/Write without reimporting the source. Hash all
        // raw channels and indices so in-place edits cannot pass a reference-only check.
        internal static Hash128 ContentFingerprint(Mesh mesh)
        {
            var hash = new Hash128();
            using (var snapshot = MeshUtility.AcquireReadOnlyMeshData(mesh))
            {
                var data = snapshot[0];
                hash.Append(mesh.GetVertexAttributes());
                hash.Append(data.vertexCount);
                hash.Append((int)data.indexFormat);
                for (int stream = 0; stream < data.vertexBufferCount; stream++)
                {
                    hash.Append(data.GetVertexData<byte>(stream));
                }

                hash.Append(data.GetIndexData<byte>());
                hash.Append(data.subMeshCount);
                for (int i = 0; i < data.subMeshCount; i++)
                {
                    var sub = data.GetSubMesh(i);
                    hash.Append(sub.indexStart);
                    hash.Append(sub.indexCount);
                    hash.Append(sub.baseVertex);
                    hash.Append(sub.firstVertex);
                    hash.Append(sub.vertexCount);
                    hash.Append((int)sub.topology);
                    var bounds = sub.bounds;
                    hash.Append(ref bounds);
                }
            }
            var meshBounds = mesh.bounds;
            hash.Append(ref meshBounds);
            // Importer changes/reimports can affect shading even with the same native Mesh.
            string path = AssetDatabase.GetAssetPath(mesh);
            if (!string.IsNullOrEmpty(path))
            {
                hash.Append(AssetDatabase.GetAssetDependencyHash(path).ToString());
            }

            if (mesh.isReadable)
            {
                hash.Append(mesh.bindposes);
                if (mesh.HasVertexAttribute(VertexAttribute.BlendWeight))
                {
                    using (var counts = mesh.GetBonesPerVertex())
                    {
                        hash.Append(counts);
                    }

                    using (var weights = mesh.GetAllBoneWeights())
                    {
                        hash.Append(weights);
                    }
                }
                if (mesh.blendShapeCount > 0)
                {
                    var dp = new Vector3[mesh.vertexCount];
                    var dn = new Vector3[mesh.vertexCount];
                    var dt = new Vector3[mesh.vertexCount];
                    for (int shape = 0; shape < mesh.blendShapeCount; shape++)
                    {
                        hash.Append(mesh.GetBlendShapeName(shape));
                        hash.Append(mesh.GetBlendShapeFrameCount(shape));
                        for (int frame = 0; frame < mesh.GetBlendShapeFrameCount(shape); frame++)
                        {
                            hash.Append(mesh.GetBlendShapeFrameWeight(shape, frame));
                            mesh.GetBlendShapeFrameVertices(shape, frame, dp, dn, dt);
                            hash.Append(dp);
                            hash.Append(dn);
                            hash.Append(dt);
                        }
                    }
                }
            }
            return hash;
        }

        bool SameMaterials()
        {
            var current = FoliageLodSelection.Materials(renderer);
            if (current.Length != materials.Length)
            {
                return false;
            }

            for (int i = 0; i < current.Length; i++)
            {
                if (current[i] != materials[i])
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>What a result mesh is made of beside the source's channels: arrays only, worked out on a worker.</summary>
        internal sealed class ResultArrays
        {
            /// <summary>The source vertex of each vertex of the result, and its indices; null where no vertex is split.</summary>
            internal List<int> vertices;
            internal int[][] indices;
            internal int duplicates;
            internal Vector3[] normals;
            internal bool recalculateTangents, usableUv0;
        }

        /// <summary>New result for every transfer; selected corners alone refer to the appended boundary copies.</summary>
        internal Mesh BuildResult(Vector3[] normals, bool recalculateTangents, CancellationToken token, out int duplicates)
        {
            var arrays = PrepareResult(normals, recalculateTangents, token);
            duplicates = arrays.duplicates;
            Mesh result = null;
            using (var steps = BuildResultSteps(arrays, token))
                while (steps.MoveNext()) result = steps.Current;
            return result;
        }

        /// <summary>The arrays of a result with these normals, one per source vertex. Reads captured arrays only: safe on a worker.</summary>
        internal ResultArrays PrepareResult(Vector3[] normals, bool recalculateTangents, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var arrays = new ResultArrays { recalculateTangents = recalculateTangents };
            for (int i = 0; i < localPositions.Length; i++)
                if (selectedVertices[i] && excludedVertices[i]) arrays.duplicates++;
            var output = new Vector3[localPositions.Length + arrays.duplicates];
            Array.Copy(localNormals, output, localNormals.Length);
            if (arrays.duplicates == 0)
            {
                for (int i = 0; i < selectedVertices.Length; i++)
                    if (selectedVertices[i]) output[i] = normals[i];
            }
            else SplitBoundary(arrays, normals, output);
            arrays.normals = output;
            token.ThrowIfCancellationRequested();
            arrays.usableUv0 = recalculateTangents && HasValidUv0(uv0, localPositions.Length, selectedIndices);
            return arrays;
        }

        // A vertex of both selected and excluded faces stays with the excluded ones; the selected take a copy after the source's vertices.
        void SplitBoundary(ResultArrays arrays, Vector3[] normals, Vector3[] output)
        {
            arrays.vertices = new List<int>(output.Length);
            var selectedMap = new int[localPositions.Length];
            for (int i = 0; i < localPositions.Length; i++)
            {
                arrays.vertices.Add(i);
                selectedMap[i] = i;
            }
            for (int i = 0; i < localPositions.Length; i++)
            {
                if (!selectedVertices[i]) continue;
                if (excludedVertices[i])
                {
                    selectedMap[i] = arrays.vertices.Count;
                    arrays.vertices.Add(i);
                }
                output[selectedMap[i]] = normals[i];
            }
            arrays.indices = new int[indices.Length][];
            for (int s = 0; s < indices.Length; s++)
                arrays.indices[s] = selectedSubmeshes[s] ? Array.ConvertAll(indices[s], v => selectedMap[v]) : indices[s];
        }

        /// <summary>
        /// The result mesh made on the main thread in steps, each one or two calls of Unity's; the last step gives the mesh, those
        /// before it null. Stopped before that (a cancel, an error), the unfinished mesh is destroyed.
        /// </summary>
        internal IEnumerator<Mesh> BuildResultSteps(ResultArrays arrays, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ValidateReadableChannels(original, false, arrays.recalculateTangents);
            var result = arrays.duplicates == 0 ? Object.Instantiate(original) : DuplicateChannels(original, arrays.vertices, token);
            bool finished = false;
            try
            {
                result.name = source.name + ResultSuffix;
                result.hideFlags = HideFlags.HideAndDontSave;
                yield return null;
                token.ThrowIfCancellationRequested();
                if (arrays.duplicates > 0) { RemapSubmeshes(result, arrays); }
                result.normals = arrays.normals;
                result.bounds = original.bounds;
                if (arrays.usableUv0)
                {
                    yield return null;
                    using var tangents = RecalculateSelectedTangents(result);
                    while (tangents.MoveNext())
                    {
                        yield return null;
                        token.ThrowIfCancellationRequested();
                    }
                }
                else if (arrays.recalculateTangents)
                {
                    UvtLog.Warn("[Foliage] UV0 is absent or degenerate; original tangents retained.");
                }
                token.ThrowIfCancellationRequested();
                VertexChannels.RaiseChanged(result);
                finished = true;
                yield return result;
            }
            finally
            {
                if (!finished) { Object.DestroyImmediate(result); }
            }
        }

        void RemapSubmeshes(Mesh result, ResultArrays arrays)
        {
            result.indexFormat = arrays.vertices.Count > 65535 ? IndexFormat.UInt32 : original.indexFormat;
            result.subMeshCount = indices.Length;
            for (int s = 0; s < indices.Length; s++)
            {
                result.SetIndices(arrays.indices[s], topology[s], s, false);
                var desc = result.GetSubMesh(s);
                desc.bounds = original.GetSubMesh(s).bounds;
                result.SetSubMesh(s, desc);
            }
        }

        // Unity can convert positions/normals/UV0 to Float32 during tangent
        // regeneration. Keep those layout changes on an owned scratch mesh.
        IEnumerator<bool> RecalculateSelectedTangents(Mesh result)
        {
            var scratch = Object.Instantiate(result);
            try
            {
                yield return true;
                scratch.RecalculateTangents();
                yield return true;
                var before = result.tangents;
                var after = scratch.tangents;
                // Excluded faces also retain their tangent frame, even after boundary splitting.
                for (int i = 0; i < localPositions.Length; i++)
                    if (!selectedVertices[i] || excludedVertices[i]) after[i] = before.Length == after.Length ? before[i] : Vector4.zero;
                result.tangents = after;
            }
            finally { Object.DestroyImmediate(scratch); }
        }

        /// <summary>Whether the triangles' UV0 can give tangents: there is one for every vertex, and no triangle is without area in it.</summary>
        internal static bool HasValidUv0(Vector2[] uv, int vertexCount, int[] triangles) =>
            uv.Length == vertexCount && triangles.Length > 0 && ValidUvTriangles(uv, triangles);

        static bool ValidUvTriangles(Vector2[] uv, int[] t)
        {
            for (int i = 0; i < t.Length; i += 3)
            {
                for (int corner = 0; corner < 3; corner++)
                {
                    if (!Finite(uv[t[i + corner]].x) || !Finite(uv[t[i + corner]].y))
                    {
                        return false;
                    }
                }

                var a = uv[t[i + 1]] - uv[t[i]];
                var b = uv[t[i + 2]] - uv[t[i]];
                if (Math.Abs(a.x * b.y - a.y * b.x) <= 1e-20f)
                {
                    return false;
                }

            }
            return true;
        }

        static Mesh DuplicateChannels(Mesh mesh, List<int> map, CancellationToken token)
        {
            var result = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            try { MeshVertexCopy.Copy(mesh, result, map, token); return result; }
            catch { Object.DestroyImmediate(result); throw; }
        }

        internal static void Destroy(Mesh mesh)
        {
            if (mesh)
            {
                VertexChannels.RaiseChanged(mesh);
                Object.DestroyImmediate(mesh);
            }
        }
        /// <summary><see cref="Destroy(Mesh)"/> for many meshes: announced together, never one call per mesh.</summary>
        internal static void Destroy(IEnumerable<Mesh> meshes)
        {
            var live = meshes.Where(mesh => mesh).Distinct().ToList();
            VertexChannels.RaiseChanged(live);
            foreach (var mesh in live) Object.DestroyImmediate(mesh);
        }

        public void Dispose()
        {
            Destroy(working);
            Destroy(original);
            working = null;
        }
    }
}
