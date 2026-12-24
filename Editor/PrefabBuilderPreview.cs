// PrefabBuilderPreview.cs — 3D scene preview helper of the LOD Setup tab.
// Manages mesh clone backup/restore and visualization modes:
//   Channel visualization (vertex colors, normals, tangents, UV channels)
//   Edge wireframe overlay (colored by EdgeAnalyzer classification)
//   Problem area highlighting (degenerate tris, false seams, unused vertices)
// The last two are looked for on the meshes first: PrefabBuilderPreview.Analysis.cs.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal partial class PrefabBuilderPreview : System.IDisposable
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

        // A copy of the mesh the preview may colour (the caller destroys it), read from the graphics card where Read/Write is
        // off; throws where neither gives it.
        static Mesh CopyToColour(Mesh mesh)
        {
            var copy = mesh.isReadable ? Object.Instantiate(mesh) : MeshAccess.ReadableCopy(mesh);
            copy.name = mesh.name;
            copy.hideFlags = HideFlags.HideAndDontSave;
            return copy;
        }

        // The same for a channel's colours: null for a mesh that cannot be read, which the log names.
        static Mesh OwnCopy(Mesh mesh)
        {
            try { return CopyToColour(mesh); }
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

        static readonly Color32 ColorNone = new Color32(200, 200, 200, 255);

        /// <summary>Show existing vertex colors using Internal-Colored shader; a mesh without any is grey.</summary>
        public void ActivateVertexColorPreview(UvToolContext ctx)
        {
            ActivateVectorChannelPreview(ctx, mesh =>
            {
                var colors = mesh.colors32;
                return colors.Length == mesh.vertexCount ? colors : Filled(mesh.vertexCount, ColorNone);
            });
        }

        static Color32[] Filled(int count, Color32 color)
        {
            var colors = new Color32[count];
            for (int i = 0; i < count; i++) colors[i] = color;
            return colors;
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
                if (!CanWear(e, out var mesh)) continue;
                var clone = OwnCopy(mesh);
                if (clone == null) continue;
                var colors = computeColors(clone);
                if (colors == null) { Object.DestroyImmediate(clone); continue; }
                ownedMeshes.Add(clone);
                Wear(e, clone, colors);
            }

            MarkActive();
        }

        static Mesh MeshOf(MeshEntry e) => e.originalMesh != null ? e.originalMesh : e.fbxMesh;

        // Whether a preview's coloured copy can stand on this entry's renderer, and the mesh to copy.
        static bool CanWear(MeshEntry e, out Mesh mesh)
        {
            mesh = MeshOf(e);
            return e.include && mesh != null && e.meshFilter != null && e.renderer is MeshRenderer && e.renderer != null;
        }

        // The one swap of every mode that colours: the copy in these colours on the entry's renderer, the preview's material in
        // every slot, and what stood there kept for Restore.
        void Wear(MeshEntry e, Mesh copy, Color32[] colors)
        {
            var authored = e.renderer.sharedMaterials;
            backups.Add(new RendererBackup
            {
                meshFilter = e.meshFilter,
                originalMesh = e.meshFilter.sharedMesh,
                originalMats = authored
            });

            copy.colors32 = colors;
            e.meshFilter.sharedMesh = copy;

            var mats = new Material[authored.Length];
            for (int i = 0; i < mats.Length; i++) mats[i] = vertexColorMat;
            e.renderer.sharedMaterials = mats;
        }

        // ═══════════════════════════════════════════════════════════
        //  Edge wireframe overlay
        // ═══════════════════════════════════════════════════════════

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

        static Color UnusedDot => Seen(PrefabBuilderPalette.UnusedVertex, .9f);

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
            foreach (var buffer in pointBuffers) view.DrawPointCloud(buffer.mesh, buffer.matrix, UnusedDot, 6);
        }

        /// <summary>Draw yellow dots for unused vertices. Call from OnSceneGUI.</summary>
        public void DrawUnusedVertexDots()
        {
            // A dot is drawn in whatever event it is asked for: the Scene view asks at its layout and at every mouse move too.
            if (unusedVertOverlays == null || Event.current.type != EventType.Repaint) return;
            if (sceneDotsFor != unusedVertOverlays || sceneDotsLod != ShownLod) BuildSceneDots();
            Handles.color = UnusedDot;
            foreach (var world in sceneDots)
                Handles.DotHandleCap(0, world, Quaternion.identity, HandleUtility.GetHandleSize(world) * 0.025f, EventType.Repaint);
        }

        // The shown level's unused vertices in world space, made once per set of overlays and level, as the edges' runs are.
        readonly List<Vector3> sceneDots = new List<Vector3>();
        object sceneDotsFor;
        int sceneDotsLod;

        void BuildSceneDots()
        {
            sceneDots.Clear();
            sceneDotsFor = unusedVertOverlays;
            sceneDotsLod = ShownLod;
            foreach (var data in unusedVertOverlays)
            {
                if (data.lod != sceneDotsLod) continue;
                for (int i = 0; i < data.mask.Length && i < data.positions.Length; i++)
                    if (data.mask[i]) sceneDots.Add(data.localToWorld.MultiplyPoint3x4(data.positions[i]));
            }
        }

        static Color GetEdgeColor(EdgeAnalyzer.EdgeFlag flags)
        {
            // Priority: NonManifold > UvSeam > HardEdge > UvFoldover > Border > Interior
            if ((flags & EdgeAnalyzer.EdgeFlag.NonManifold) != 0) return Seen(PrefabBuilderPalette.NonManifold, .9f);
            if ((flags & EdgeAnalyzer.EdgeFlag.UvSeam) != 0) return Seen(PrefabBuilderPalette.UvSeam, .8f);
            if ((flags & EdgeAnalyzer.EdgeFlag.HardEdge) != 0) return Seen(PrefabBuilderPalette.HardEdge, .8f);
            if ((flags & EdgeAnalyzer.EdgeFlag.UvFoldover) != 0) return Seen(PrefabBuilderPalette.UvFoldover, .8f);
            if ((flags & EdgeAnalyzer.EdgeFlag.Border) != 0) return Seen(PrefabBuilderPalette.Border, .9f);
            // Faint in the Scene view; the 3D canvas leaves a line this faint out.
            return Seen(PrefabBuilderPalette.Interior, .15f);
        }

        static Color Seen(Color color, float alpha)
        {
            color.a = alpha;
            return color;
        }

        // ═══════════════════════════════════════════════════════════
        //  Restore
        // ═══════════════════════════════════════════════════════════

        public void Restore()
        {
            DropAnalysis();
            // The overrides are released together, once per prefab instance, and the copies go after that: a release knows
            // what the preview left by the copy, which must still be there.
            using (CheckerTexturePreview.BatchReleases())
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
                foreach (var mesh in ownedMeshes) CheckerTexturePreview.DestroyAfterRelease(mesh);
            }
            backups.Clear();
            ownedMeshes.Clear();

            ClearBuffers(edgeBuffers); ClearBuffers(pointBuffers); pointBuffersReady = false;
            edgeOverlays = null;
            unusedVertOverlays = null;
            sceneEdgeRuns.Clear(); sceneEdgeRunsFor = null;
            sceneDots.Clear(); sceneDotsFor = null;
            shownIn = null;

            if (isActive)
            {
                isActive = false;
                if (ActiveInstance == this) ActiveInstance = null;
                PreviewMeshSwaps.Unregister(this);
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
            analysis.Dispose();
            CheckerTexturePreview.DestroyAfterRelease(vertexColorMat);
            vertexColorMat = null;
        }

        // While its copies stand in the scene the preview is listed in PreviewMeshSwaps: an Undo, a refresh of the context, a save
        // or another preview puts the model's own meshes back first, so that no copy is read or saved as the model's.
        void MarkActive()
        {
            isActive = true;
            ActiveInstance = this;
            PreviewMeshSwaps.Register(this, _ => TakeOff(), CollectMaterialLayers);
            SceneView.RepaintAll();
        }

        /// <summary>Raised when something else than the tab put the model's own meshes back: the mode is off then.</summary>
        internal System.Action TakenOff;

        void TakeOff()
        {
            Restore();
            TakenOff?.Invoke();
        }

        void CollectMaterialLayers(Renderer renderer, List<PreviewSafetyGuard.MaterialLayer> layers)
        {
            foreach (var b in backups)
                if (b.meshFilter != null && b.meshFilter.gameObject == renderer.gameObject)
                    layers.Add(new PreviewSafetyGuard.MaterialLayer(vertexColorMat, b.originalMats));
        }
    }
}
