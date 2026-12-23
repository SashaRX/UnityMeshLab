// PrefabBuilderPreview.cs — 3D scene preview helper of the LOD Setup tab.
// Manages mesh clone backup/restore and visualization modes:
//   Channel visualization (vertex colors, normals, tangents, UV channels)
//   Edge wireframe overlay (colored by EdgeAnalyzer classification)
//   Problem area highlighting (degenerate tris, false seams, unused vertices)

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal class PrefabBuilderPreview : System.IDisposable
    {
        // ── Backup ──

        struct RendererBackup
        {
            public MeshFilter meshFilter;
            public Mesh originalMesh;
            public Material[] originalMats;
        }

        readonly List<RendererBackup> backups = new List<RendererBackup>();
        readonly List<Mesh> ownedMeshes = new List<Mesh>();
        Material vertexColorMat;
        bool isActive;

        // ── Safety guard: static instance for domain reload cleanup ──

        internal static PrefabBuilderPreview ActiveInstance { get; private set; }

        internal static void RestoreIfActive()
        {
            if (ActiveInstance != null && ActiveInstance.isActive)
                ActiveInstance.Restore();
        }

        // ── Edge wireframe data ──

        internal struct EdgeSegment
        {
            public Vector3 a, b;
            public EdgeAnalyzer.EdgeFlag flags;
        }

        List<(int lod, List<EdgeSegment> segments, Matrix4x4 localToWorld, Matrix4x4 localToPreview)> edgeOverlays;

        // The overlays are read of every level at once and drawn of the one the canvas shows (its LOD row): the levels of
        // a model stand in one place, and the edges of all of them over each other cannot be told apart.
        UvToolContext shownIn;
        int ShownLod => shownIn != null ? shownIn.PreviewLod : 0;

        public bool HasEdgeOverlays => edgeOverlays != null && edgeOverlays.Count > 0;

        // ── Problem area data (for OnSceneGUI dots) ──

        internal struct UnusedVertData
        {
            public int lod;
            public Vector3[] positions;
            public bool[] mask;
            public Matrix4x4 localToWorld;
            public Matrix4x4 localToPreview;
        }

        List<UnusedVertData> unusedVertOverlays;
        readonly List<(Mesh mesh, Matrix4x4 matrix)> edgeBuffers = new List<(Mesh, Matrix4x4)>();
        readonly List<(Mesh mesh, Matrix4x4 matrix)> pointBuffers = new List<(Mesh, Matrix4x4)>();
        bool pointBuffersReady;
        // The level each set of buffers was made of.
        int edgeBuffersLod, pointBuffersLod;
        static void ClearBuffers(List<(Mesh mesh, Matrix4x4 matrix)> buffers)
        {
            for (int i = 0; i < buffers.Count; ++i)
                if (buffers[i].mesh) Object.DestroyImmediate(buffers[i].mesh);
            buffers.Clear();
        }
        static Mesh OverlayMesh(List<Vector3> positions, List<Color> colors, MeshTopology topology)
        {
            var mesh = new Mesh { name = "MeshLab diagnostic source", hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
            var indices = new int[positions.Count];
            for (int i = 0; i < indices.Length; ++i) indices[i] = i;
            mesh.SetVertices(positions);
            if (colors != null) mesh.SetColors(colors);
            mesh.SetIndices(indices, topology, 0);
            return mesh;
        }

        /// <summary>
        /// A copy of the mesh the preview may colour (the caller destroys it), read from the graphics card where Read/Write
        /// is off; null where neither gives it: the tab's own read of the same mesh says so.
        /// </summary>
        static Mesh OwnCopy(Mesh mesh)
        {
            try
            {
                var copy = mesh.isReadable ? Object.Instantiate(mesh) : MeshAccess.ReadableCopy(mesh);
                copy.name = mesh.name;
                copy.hideFlags = HideFlags.HideAndDontSave;
                return copy;
            }
            catch (System.Exception ex)
            {
                UvtLog.Warn($"[LOD Setup] '{mesh.name}' could not be read for the preview: {ex.Message}");
                return null;
            }
        }

        public bool HasUnusedVertOverlays => unusedVertOverlays != null && unusedVertOverlays.Count > 0;

        // ── Material ──

        void EnsureMaterial()
        {
            if (vertexColorMat != null) return;
            var sh = Shader.Find("Hidden/Internal-Colored");
            if (sh == null) return;
            vertexColorMat = new Material(sh)
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            vertexColorMat.SetInt("_SrcBlend", (int)BlendMode.One);
            vertexColorMat.SetInt("_DstBlend", (int)BlendMode.Zero);
            vertexColorMat.SetInt("_Cull", (int)CullMode.Back);
            vertexColorMat.SetInt("_ZWrite", 1);
        }

        // ═══════════════════════════════════════════════════════════
        //  Channel visualization modes
        // ═══════════════════════════════════════════════════════════

        /// <summary>Show existing vertex colors using Internal-Colored shader.</summary>
        public void ActivateVertexColorPreview(UvToolContext ctx)
        {
            Restore();
            EnsureMaterial();
            if (vertexColorMat == null || ctx?.MeshEntries == null) return;

            foreach (var e in ctx.MeshEntries)
            {
                if (!e.include || e.renderer == null || e.meshFilter == null) continue;
                var mr = e.renderer as MeshRenderer;
                if (mr == null) continue;
                Mesh mesh = e.originalMesh ?? e.fbxMesh;
                if (mesh == null) continue;

                backups.Add(new RendererBackup
                {
                    meshFilter = e.meshFilter,
                    originalMesh = e.meshFilter.sharedMesh,
                    originalMats = mr.sharedMaterials
                });

                // Ensure mesh has vertex colors; if not, add white
                var clone = OwnCopy(mesh);
                if (clone == null) continue;
                ownedMeshes.Add(clone);
                if (clone.colors32 == null || clone.colors32.Length != clone.vertexCount)
                {
                    var colors = new Color32[clone.vertexCount];
                    for (int i = 0; i < colors.Length; i++)
                        colors[i] = new Color32(200, 200, 200, 255);
                    clone.colors32 = colors;
                }
                e.meshFilter.sharedMesh = clone;

                var mats = new Material[mr.sharedMaterials.Length];
                for (int i = 0; i < mats.Length; i++) mats[i] = vertexColorMat;
                mr.sharedMaterials = mats;
            }

            MarkActive();
        }

        /// <summary>Encode normals as RGB vertex colors: (normal * 0.5 + 0.5).</summary>
        public void ActivateNormalsPreview(UvToolContext ctx)
        {
            ActivateVectorChannelPreview(ctx, mesh =>
            {
                var normals = mesh.normals;
                if (normals == null || normals.Length != mesh.vertexCount) return null;
                var colors = new Color32[mesh.vertexCount];
                for (int i = 0; i < colors.Length; i++)
                {
                    var n = normals[i];
                    colors[i] = new Color32(
                        (byte)((n.x * 0.5f + 0.5f) * 255f),
                        (byte)((n.y * 0.5f + 0.5f) * 255f),
                        (byte)((n.z * 0.5f + 0.5f) * 255f),
                        255);
                }
                return colors;
            });
        }

        /// <summary>Encode tangents.xyz as RGB vertex colors: (tangent * 0.5 + 0.5).</summary>
        public void ActivateTangentsPreview(UvToolContext ctx)
        {
            ActivateVectorChannelPreview(ctx, mesh =>
            {
                var tangents = mesh.tangents;
                if (tangents == null || tangents.Length != mesh.vertexCount) return null;
                var colors = new Color32[mesh.vertexCount];
                for (int i = 0; i < colors.Length; i++)
                {
                    var t = tangents[i];
                    colors[i] = new Color32(
                        (byte)((t.x * 0.5f + 0.5f) * 255f),
                        (byte)((t.y * 0.5f + 0.5f) * 255f),
                        (byte)((t.z * 0.5f + 0.5f) * 255f),
                        (byte)((t.w * 0.5f + 0.5f) * 255f));
                }
                return colors;
            });
        }

        /// <summary>Encode UV channel as RG vertex colors: R=frac(U), G=frac(V).</summary>
        public void ActivateUvPreview(UvToolContext ctx, int channel)
        {
            ActivateVectorChannelPreview(ctx, mesh =>
            {
                var uvList = new List<Vector2>();
                mesh.GetUVs(channel, uvList);
                if (uvList.Count != mesh.vertexCount) return null;
                var colors = new Color32[mesh.vertexCount];
                for (int i = 0; i < colors.Length; i++)
                {
                    var uv = uvList[i];
                    float u = uv.x - Mathf.Floor(uv.x);
                    float v = uv.y - Mathf.Floor(uv.y);
                    colors[i] = new Color32(
                        (byte)(u * 255f),
                        (byte)(v * 255f),
                        0, 255);
                }
                return colors;
            });
        }

        /// <summary>Generic: clone mesh, compute colors via delegate, swap material.</summary>
        void ActivateVectorChannelPreview(UvToolContext ctx,
            System.Func<Mesh, Color32[]> computeColors)
        {
            Restore();
            EnsureMaterial();
            if (vertexColorMat == null || ctx?.MeshEntries == null) return;

            foreach (var e in ctx.MeshEntries)
            {
                if (!e.include || e.renderer == null || e.meshFilter == null) continue;
                var mr = e.renderer as MeshRenderer;
                if (mr == null) continue;
                Mesh mesh = e.originalMesh ?? e.fbxMesh;
                if (mesh == null) continue;

                var clone = OwnCopy(mesh);
                if (clone == null) continue;
                var colors = computeColors(clone);
                if (colors == null) { Object.DestroyImmediate(clone); continue; }
                ownedMeshes.Add(clone);

                backups.Add(new RendererBackup
                {
                    meshFilter = e.meshFilter,
                    originalMesh = e.meshFilter.sharedMesh,
                    originalMats = mr.sharedMaterials
                });

                clone.colors32 = colors;
                e.meshFilter.sharedMesh = clone;

                var mats = new Material[mr.sharedMaterials.Length];
                for (int i = 0; i < mats.Length; i++) mats[i] = vertexColorMat;
                mr.sharedMaterials = mats;
            }

            MarkActive();
        }

        // ═══════════════════════════════════════════════════════════
        //  Problem area visualization
        // ═══════════════════════════════════════════════════════════

        static readonly Color32 ColorHealthy    = new Color32(60, 180, 80, 255);
        static readonly Color32 ColorDegenerate = new Color32(255, 40, 40, 255);
        static readonly Color32 ColorWeld       = new Color32(40, 220, 220, 255);
        internal static readonly Color32 ColorSmallFace = new Color32(255, 150, 30, 255);
        internal static readonly Color32 ColorShortEdge = new Color32(230, 60, 230, 255);

        // Tiny faces (orange), the vertices on short edges (magenta) and degenerate faces (red),
        // by MeshValidation's thresholds and its degenerate test, the one Validate Models reports by.
        static void MarkGeometry(Mesh mesh, Color32[] colors, double maxFaceArea, double maxEdgeLength)
        {
            var positions = mesh.vertices;
            var triangles = MeshValidation.Triangles(mesh);
            MarkFaces(triangles, MeshValidation.SmallFaceMask(positions, triangles, maxFaceArea), colors, ColorSmallFace);
            var (_, _, onShort) = MeshValidation.ShortEdges(positions, triangles, maxEdgeLength);
            for (int v = 0; v < onShort.Length && v < colors.Length; v++)
                if (onShort[v]) colors[v] = ColorShortEdge;
            MarkFaces(triangles, MeshValidation.DegenerateFaceMask(positions, triangles), colors, ColorDegenerate);
        }

        static void MarkFaces(int[] triangles, bool[] faces, Color32[] colors, Color32 color)
        {
            for (int f = 0; f < faces.Length; f++)
            {
                if (!faces[f]) continue;
                for (int k = 0; k < 3; k++)
                {
                    int v = triangles[f * 3 + k];
                    if (v >= 0 && v < colors.Length) colors[v] = color;
                }
            }
        }

        /// <summary>
        /// Colours each mesh's problems: degenerate faces red, faces of at most
        /// <paramref name="maxFaceArea"/> m² orange, edges of at most <paramref name="maxEdgeLength"/> m
        /// magenta, weld candidates cyan; unused vertices as dots.
        /// </summary>
        public void ActivateProblemPreview(UvToolContext ctx)
        {
            var defaults = ModelRequirements.Default;
            ActivateProblemPreview(ctx, defaults.maxFaceArea, defaults.maxEdgeLength);
        }

        public void ActivateProblemPreview(UvToolContext ctx, double maxFaceArea, double maxEdgeLength)
        {
            Restore();
            EnsureMaterial();
            if (vertexColorMat == null || ctx?.MeshEntries == null) return;

            unusedVertOverlays = new List<UnusedVertData>();
            shownIn = ctx;

            foreach (var e in ctx.MeshEntries)
            {
                if (!e.include || e.renderer == null || e.meshFilter == null) continue;
                var mr = e.renderer as MeshRenderer;
                if (mr == null) continue;
                Mesh mesh = e.originalMesh ?? e.fbxMesh;
                if (mesh == null) continue;
                // Every read below is of the copy: with Read/Write off the mesh itself gives nothing.
                var clone = OwnCopy(mesh);
                if (clone == null) continue;
                ownedMeshes.Add(clone);
                mesh = clone;

                var colors = new Color32[mesh.vertexCount];
                for (int i = 0; i < colors.Length; i++) colors[i] = ColorHealthy;
                MarkGeometry(mesh, colors, maxFaceArea, maxEdgeLength);

                // Weld candidates → cyan (false seams via Uv0Analyzer)
                var seamVerts = Uv0Analyzer.GetFalseSeamVertices(mesh);
                if (seamVerts != null)
                {
                    foreach (int vi in seamVerts)
                        if (vi >= 0 && vi < colors.Length && colors[vi].Equals(ColorHealthy))
                            colors[vi] = ColorWeld;
                }

                backups.Add(new RendererBackup
                {
                    meshFilter = e.meshFilter,
                    originalMesh = e.meshFilter.sharedMesh,
                    originalMats = mr.sharedMaterials
                });

                clone.colors32 = colors;
                e.meshFilter.sharedMesh = clone;

                var mats = new Material[mr.sharedMaterials.Length];
                for (int i = 0; i < mats.Length; i++) mats[i] = vertexColorMat;
                mr.sharedMaterials = mats;

                // Unused vertex data for scene dots
                var unusedMask = MeshHygieneUtility.GetUnusedVertexMask(mesh);
                if (unusedMask != null)
                {
                    bool hasAny = false;
                    for (int i = 0; i < unusedMask.Length; i++)
                        if (unusedMask[i]) { hasAny = true; break; }
                    if (hasAny)
                    {
                        unusedVertOverlays.Add(new UnusedVertData
                        {
                            lod = e.lodIndex,
                            positions = mesh.vertices,
                            mask = unusedMask,
                            localToWorld = e.renderer.transform.localToWorldMatrix,
                            localToPreview = ctx.PreviewMatrix(e.renderer.transform)
                        });
                    }
                }
            }

            MarkActive();
        }

        // ═══════════════════════════════════════════════════════════
        //  Edge wireframe overlay
        // ═══════════════════════════════════════════════════════════

        /// <summary>Build edge overlay data for all mesh entries (call once, draw every frame).</summary>
        public void BuildEdgeOverlays(UvToolContext ctx)
        {
            ClearBuffers(edgeBuffers);
            edgeOverlays = new List<(int, List<EdgeSegment>, Matrix4x4, Matrix4x4)>();
            shownIn = ctx;
            if (ctx?.MeshEntries == null) return;

            foreach (var e in ctx.MeshEntries)
            {
                if (!e.include || e.renderer == null) continue;
                Mesh mesh = e.originalMesh ?? e.fbxMesh;
                if (mesh == null) continue;
                bool isCopy = false;
                if (!mesh.isReadable)
                {
                    mesh = OwnCopy(mesh);
                    if (mesh == null) continue;
                    isCopy = true;
                }

                var verts = mesh.vertices;
                int vertCount = mesh.vertexCount;
                var posGroup = EdgeAnalyzer.BuildPositionGroups(verts, vertCount);

                // Map: group → first vertex index (for position lookup)
                var groupToVert = new Dictionary<int, int>();
                for (int i = 0; i < vertCount; i++)
                {
                    if (!groupToVert.ContainsKey(posGroup[i]))
                        groupToVert[posGroup[i]] = i;
                }

                EdgeAnalyzer.Analyze(mesh, out var edges);
                var segments = new List<EdgeSegment>(edges.Count);

                foreach (var kv in edges)
                {
                    var info = kv.Value;
                    if (!groupToVert.TryGetValue(info.vertA, out int vA)) continue;
                    if (!groupToVert.TryGetValue(info.vertB, out int vB)) continue;

                    segments.Add(new EdgeSegment
                    {
                        a = verts[vA],
                        b = verts[vB],
                        flags = info.flags
                    });
                }

                if (segments.Count > 0)
                    edgeOverlays.Add((e.lodIndex, segments, e.renderer.transform.localToWorldMatrix, ctx.PreviewMatrix(e.renderer.transform)));
                if (isCopy) Object.DestroyImmediate(mesh);
            }
        }

        /// <summary>Draw edge wireframe in scene view. Call from OnSceneGUI.</summary>
        public void DrawEdgeWireframe(SceneView sv)
        {
            if (edgeOverlays == null || Event.current.type != EventType.Repaint) return;
            if (sceneEdgeRunsFor != edgeOverlays || sceneEdgeRunsLod != ShownLod) BuildSceneEdgeRuns();
            // The segments in their own order, each run of one colour in one call: what a line per segment drew.
            foreach (var (color, points) in sceneEdgeRuns)
            {
                Handles.color = color;
                Handles.DrawLines(points);
            }
        }

        // The shown level's edges in world space, as runs of consecutive segments of one colour, made once per set of overlays
        // and level (each holds its placement): the Scene view repaints often, and a call and two transforms per segment held it.
        readonly List<(Color color, Vector3[] points)> sceneEdgeRuns = new List<(Color, Vector3[])>();
        object sceneEdgeRunsFor;
        int sceneEdgeRunsLod;

        void BuildSceneEdgeRuns()
        {
            sceneEdgeRuns.Clear();
            sceneEdgeRunsFor = edgeOverlays;
            sceneEdgeRunsLod = ShownLod;
            var points = new List<Vector3>();
            Color current = default;
            void Flush()
            {
                if (points.Count > 0) sceneEdgeRuns.Add((current, points.ToArray()));
                points.Clear();
            }
            foreach (var (lod, segments, matrix, _) in edgeOverlays)
            {
                if (lod != sceneEdgeRunsLod) continue;
                foreach (var seg in segments)
                {
                    var color = GetEdgeColor(seg.flags);
                    if (points.Count > 0 && color != current) Flush();
                    current = color;
                    points.Add(matrix.MultiplyPoint3x4(seg.a));
                    points.Add(matrix.MultiplyPoint3x4(seg.b));
                }
            }
            Flush();
        }

        /// <summary>The same edge wireframe in the shared 3D canvas.</summary>
        public void DrawEdgeWireframe(MeshViewport3D view)
        {
            if (edgeOverlays == null) return;
            if (edgeBuffersLod != ShownLod) ClearBuffers(edgeBuffers);
            if (edgeBuffers.Count == 0) {
                edgeBuffersLod = ShownLod;
                foreach (var (lod, segments, _, matrix) in edgeOverlays) {
                    if (lod != edgeBuffersLod) continue;
                    var positions = new List<Vector3>(); var colors = new List<Color>();
                    foreach (var segment in segments) {
                        var color = GetEdgeColor(segment.flags);
                        if (color.a < .2f) continue;
                        positions.Add(segment.a); positions.Add(segment.b); colors.Add(color); colors.Add(color);
                    }
                    edgeBuffers.Add((OverlayMesh(positions, colors, MeshTopology.Lines), matrix));
                }
            }
            foreach (var buffer in edgeBuffers) view.DrawLineMesh(buffer.mesh, buffer.matrix, Color.white);
        }

        /// <summary>Unused-vertex dots of the shown level: one cached cloud a mesh, billboard expansion on the GPU.</summary>
        public void DrawUnusedVertexDots(MeshViewport3D view)
        {
            if (unusedVertOverlays == null) return;
            if (!pointBuffersReady || pointBuffersLod != ShownLod) {
                ClearBuffers(pointBuffers);
                pointBuffersLod = ShownLod;
                foreach (var data in unusedVertOverlays) {
                    if (data.lod != pointBuffersLod) continue;
                    var positions = new List<Vector3>();
                    for (int i = 0; i < data.mask.Length && i < data.positions.Length; ++i) if (data.mask[i]) positions.Add(data.positions[i]);
                    pointBuffers.Add((OverlayMesh(positions, null, MeshTopology.Points), data.localToPreview));
                }
                pointBuffersReady = true;
            }
            foreach (var buffer in pointBuffers) view.DrawPointCloud(buffer.mesh, buffer.matrix, new Color(1f, .86f, .16f, .9f), 6);
        }

        /// <summary>Draw yellow dots for unused vertices. Call from OnSceneGUI.</summary>
        public void DrawUnusedVertexDots()
        {
            if (unusedVertOverlays == null) return;

            Handles.color = new Color(1f, 0.86f, 0.16f, 0.9f);
            foreach (var data in unusedVertOverlays)
            {
                if (data.lod != ShownLod) continue;
                for (int i = 0; i < data.mask.Length && i < data.positions.Length; i++)
                {
                    if (!data.mask[i]) continue;
                    Vector3 world = data.localToWorld.MultiplyPoint3x4(data.positions[i]);
                    float size = HandleUtility.GetHandleSize(world) * 0.025f;
                    Handles.DotHandleCap(0, world, Quaternion.identity, size, EventType.Repaint);
                }
            }
        }

        static Color GetEdgeColor(EdgeAnalyzer.EdgeFlag flags)
        {
            // Priority: NonManifold > UvSeam > HardEdge > UvFoldover > Border > Interior
            if ((flags & EdgeAnalyzer.EdgeFlag.NonManifold) != 0)
                return new Color(1f, 0.2f, 0.2f, 0.9f);
            if ((flags & EdgeAnalyzer.EdgeFlag.UvSeam) != 0)
                return new Color(1f, 0.9f, 0.2f, 0.8f);
            if ((flags & EdgeAnalyzer.EdgeFlag.HardEdge) != 0)
                return new Color(0.3f, 0.5f, 1f, 0.8f);
            if ((flags & EdgeAnalyzer.EdgeFlag.UvFoldover) != 0)
                return new Color(1f, 0.3f, 0.9f, 0.8f);
            if ((flags & EdgeAnalyzer.EdgeFlag.Border) != 0)
                return new Color(1f, 1f, 1f, 0.9f);
            // Interior
            return new Color(0.4f, 0.4f, 0.4f, 0.15f);
        }

        // ═══════════════════════════════════════════════════════════
        //  Restore
        // ═══════════════════════════════════════════════════════════

        public void Restore()
        {
            foreach (var b in backups)
            {
                if (b.meshFilter == null) continue;
                b.meshFilter.sharedMesh = b.originalMesh;
                CheckerTexturePreview.ReleasePreviewMeshOverride(b.meshFilter);
                var mr = b.meshFilter.GetComponent<MeshRenderer>();
                if (mr != null)
                {
                    mr.sharedMaterials = b.originalMats;
                    CheckerTexturePreview.ReleasePreviewOverrides(mr);
                }
            }
            backups.Clear();
            foreach (var mesh in ownedMeshes)
                if (mesh != null) Object.DestroyImmediate(mesh);
            ownedMeshes.Clear();

            ClearBuffers(edgeBuffers); ClearBuffers(pointBuffers); pointBuffersReady = false;
            edgeOverlays = null;
            unusedVertOverlays = null;
            shownIn = null;

            if (isActive)
            {
                isActive = false;
                if (ActiveInstance == this) ActiveInstance = null;
                SceneView.RepaintAll();
            }
        }

        public void Dispose()
        {
            Dispose(true);
            System.GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!disposing) return;
            Restore();
            if (vertexColorMat != null) Object.DestroyImmediate(vertexColorMat);
            vertexColorMat = null;
        }

        void MarkActive()
        {
            isActive = true;
            ActiveInstance = this;
            SceneView.RepaintAll();
        }
    }
}
