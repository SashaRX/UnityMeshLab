using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    // All Unity objects are read on the main thread. Workers only see these snapshots.
    // Geometry is expressed in the capture space (the source root or a hierarchy node).
    internal sealed partial class RemeshSource
    {
        const string EmissionMapProperty = "_EmissionMap";

        // Async captures must finish texture readbacks before workers use the snapshot.
        internal Task TextureReadbacks = Task.CompletedTask;

        public Vector3[] positions, normals;
        public Vector4[] tangents;
        public Vector2[] uv;
        public Vector2[] uv2;               // lightmap UVs; zero where the source mesh has none
        public Color[] colors;       // per vertex; white where the source mesh has none
        public bool hasColors;       // any contributing mesh carried vertex colours
        public int[] indices, faceMaterials;
        public int[] faceLightmaps;  // per face: index into lightmapRefs/lightmaps, -1 when the renderer had none
        // Unique (texture, direction, scaleOffset) triples the faces reference. The
        // pixels are NOT read at capture: a Beauty bake calls ReadLightmaps on the
        // main thread right before it runs and ReleaseLightmaps after, so Materials
        // bakes never pay for them and the float readbacks live only during the bake.
        public LightmapRef[] lightmapRefs;
        public RemeshBeauty.Lightmap[] lightmaps; // decoded linear, null outside a Beauty bake

        internal sealed class LightmapRef
        {
            public Texture2D color, direction;
            public Vector4 scaleOffset;
        }

        /// <summary>Reads the referenced lightmap regions (main thread), all in one call: each is a readback the editor waits for.
        /// No-op when already read.</summary>
        public void ReadLightmaps()
        {
            foreach (bool _ in LightmapSteps()) { /* every region at once */ }
        }

        /// <summary>As <see cref="ReadLightmaps"/>, without waiting for the GPU where it can answer later, else a few ms a frame.
        /// Cancelled halfway, it leaves none read.</summary>
        internal async Task ReadLightmapsAsync(CancellationToken token)
        {
            if (lightmaps != null || lightmapRefs == null) return;
            var frame = new RemeshFrameSlice();
            if (!SystemInfo.supportsAsyncGPUReadback) {
                foreach (bool _ in LightmapSteps()) await frame.Rest(token);
                return;
            }
            var asked = new List<Task<RemeshBeauty.Lightmap>>();
            var blit = RemeshBeauty.LightmapBlit();
            try {
                long onTheWay = 0;
                foreach (var map in lightmapRefs) {
                    asked.Add(RemeshBeauty.ReadLightmapAsync(map.color, map.direction, map.scaleOffset, blit, out long texels));
                    onTheWay += texels;
                    // Many small regions travel together; the large ones do not fill the card's memory.
                    if (onTheWay >= RemeshBeauty.MaxLightmapPixels) {
                        await GpuReadback.AwaitReadbacks(Task.WhenAll(asked), token);
                        onTheWay = 0;
                    }
                    await frame.Rest(token);
                }
                await GpuReadback.AwaitReadbacks(Task.WhenAll(asked), token);
                lightmaps = asked.ConvertAll(map => map.Result).ToArray();
            }
            finally {
                Object.DestroyImmediate(blit);
                if (lightmaps == null) _ = GpuReadback.ObserveFailure(Task.WhenAll(asked));
            }
        }

        IEnumerable<bool> LightmapSteps()
        {
            if (lightmaps != null || lightmapRefs == null) yield break;
            var read = new RemeshBeauty.Lightmap[lightmapRefs.Length];
            for (int i = 0; i < read.Length; ++i) {
                read[i] = RemeshBeauty.ReadLightmap(lightmapRefs[i].color, lightmapRefs[i].direction, lightmapRefs[i].scaleOffset);
                yield return true;
            }
            lightmaps = read;
        }

        public void ReleaseLightmaps() { lightmaps = null; }
        public Surface[] materials;
        public float diagonal;
        // Of a cut of a model (Near): which way the whole model's faces look, as RemeshBaker.ProbeWinding answers, since the
        // faces of the cut alone may not tell. Null: the bake probes this snapshot.
        internal int? wholeWinding;
        // World-horizontal floor expressed in the capture space, including FBX
        // axis conversion and nonuniform scale. It is a plane normal, not a direction.
        internal Vector3 groundNormal = Vector3.up;
        public string[] warnings = Array.Empty<string>();

        /// <summary>A mesh of the source the capture cannot take: it is missing from the result.</summary>
        internal readonly struct LeftOutMesh
        {
            public readonly Renderer renderer;
            public readonly string name;
            /// <summary>Why, in a few words: "no UV0".</summary>
            public readonly string reason;

            public LeftOutMesh(Renderer renderer, string reason)
            {
                this.renderer = renderer;
                name = renderer ? renderer.name : "";
                this.reason = reason;
            }
        }

        internal const string NoUvReason = "no UV0", DraftUvReason = "its UV0 is a placeholder: unwrap it first",
            NoMaterialReason = "empty material slot", NoSurfaceReason = "only lines or points", TextureLimitReason = "over 512 MiB of textures",
            NothingReason = "no triangles, or all of them at one point";

        // A mesh left out while it is read: the message goes to the log, the reason to the tab.
        sealed class LeftOutException : InvalidOperationException
        {
            public readonly string reason;
            public LeftOutException(string message, string reason) : base(message) { this.reason = reason; }
        }

        /// <summary>
        /// The meshes left out, as one sentence: "3 of 14 meshes were left out: Roof (no UV0), Door (empty material slot),
        /// Sign (no UV0)." The first few are named. Null when every mesh was taken.
        /// </summary>
        internal static string LeftOutWords(IReadOnlyList<LeftOutMesh> leftOut, int meshes)
        {
            const int named = 5;
            int count = leftOut?.Count ?? 0;
            if (count == 0) return null;
            var names = new List<string>(named);
            for (int i = 0; i < count && i < named; ++i) names.Add(leftOut[i].name + " (" + leftOut[i].reason + ")");
            return $"{UiNumber.Count(count)} of {UiNumber.Count(meshes)} {(meshes == 1 ? "mesh" : "meshes")} {(count == 1 ? "was" : "were")} left out: " + string.Join(", ", names) +
                (count > named ? $" and {UiNumber.Count(count - named)} more." : ".");
        }
        // Which captured renderer each vertex came from, and that renderer's local →
        // capture-space matrix: the oriented-box shape measures every renderer's
        // (filtered) geometry along its own authored axes.
        public int[] vertexRenderer;
        public Matrix4x4[] rendererToSpace;
        public int[] rendererLayer;   // GameObject layer per captured renderer (light culling masks)

        internal sealed class Image
        {
            // A byte has 256 linear values, and a bake asks for them twelve times a sample.
            static readonly float[] SrgbToLinear = LinearOfBytes();
            static float[] LinearOfBytes()
            {
                var linear = new float[256];
                for (int i = 0; i < linear.Length; ++i) linear[i] = Mathf.GammaToLinearSpace(i / 255f);
                return linear;
            }
            public Color32[] pixels;
            public bool srgb;
            // GPU readback preserves unscaled canonical channels. Alpha records
            // the source shader's platform-specific Z reconstruction convention.
            public bool normalReadback;
            public Color[] hdrPixels;
            public int width, height;
            public TextureWrapMode wrapU, wrapV;
            public Color Sample(Vector2 uv)
            {
                float x = uv.x * width - 0.5f, y = uv.y * height - 0.5f;
                int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
                float fx = x - ix, fy = y - iy;
                return Color.LerpUnclamped(Color.LerpUnclamped(At(ix, iy), At(ix + 1, iy), fx),
                    Color.LerpUnclamped(At(ix, iy + 1), At(ix + 1, iy + 1), fx), fy);
            }
            Color At(int x, int y)
            {
                int index = Wrap(y, height, wrapV) * width + Wrap(x, width, wrapU);
                if (hdrPixels != null) return srgb ? hdrPixels[index].linear : hdrPixels[index];
                var c = pixels[index];
                return srgb ? new Color(SrgbToLinear[c.r], SrgbToLinear[c.g], SrgbToLinear[c.b], c.a / 255f) : (Color)c;
            }
            static int Wrap(int x, int size, TextureWrapMode mode)
            {
                if (mode == TextureWrapMode.Clamp) return Mathf.Clamp(x, 0, size - 1);
                if (mode == TextureWrapMode.MirrorOnce) return Mathf.Clamp(x < 0 ? -x - 1 : x, 0, size - 1);
                int period = mode == TextureWrapMode.Mirror ? size * 2 : size;
                int v = ((x % period) + period) % period;
                return v < size ? v : period - 1 - v;
            }
        }
        internal sealed class Map
        {
            public Image image;
            public Vector2 scale = Vector2.one, offset;
            public Color Sample(Vector2 uv, Color fallback) => image == null ? fallback : image.Sample(Vector2.Scale(uv, scale) + offset);
        }
        internal sealed class Surface
        {
            public Map color, normal, metal, ao, emission;
            public Color tint, emissionTint;
            public float metallic, smoothness, normalScale, aoStrength;
            public RemeshNormalFrame.Mode normalFrameMode;
            public bool smoothnessFromAlbedo;
            // The material renders both sides (Cull Off / double-sided), so its back
            // faces are surface the player sees.
            public bool twoSided;
        }

        /// <summary>
        /// Per source face, whether its back counts as surface too; null when no face
        /// does. FromMaterials reads the captured materials' cull / double-sided state.
        /// </summary>
        public bool[] TwoSidedFaces(RemeshBackfaces mode)
        {
            if (mode == RemeshBackfaces.Never || faceMaterials == null) return null;
            var result = new bool[faceMaterials.Length];
            bool any = false;
            for (int f = 0; f < result.Length; ++f) {
                bool two = mode == RemeshBackfaces.Always ||
                    (materials != null && faceMaterials[f] >= 0 && faceMaterials[f] < materials.Length && materials[faceMaterials[f]].twoSided);
                result[f] = two; any |= two;
            }
            return any ? result : null;
        }

        /// <summary>
        /// Whether a material renders its back faces: a cull-mode property set to Off
        /// (Standard, URP and most master shaders expose `_Cull` or `_CullMode`), or
        /// a double-sided switch (HDRP `_DoubleSidedEnable`, `_TwoSided`,
        /// `_DoubleSided`). A `Cull Off` baked into the shader without a property is
        /// invisible from here — the remesh stage's Source backfaces = Always covers it.
        /// </summary>
        internal static bool IsTwoSided(Material m)
        {
            if (!m) return false;
            foreach (var name in new[] { "_Cull", "_CullMode", "_CullingMode" })
                if (m.HasProperty(name) && Mathf.RoundToInt(m.GetFloat(name)) == (int)UnityEngine.Rendering.CullMode.Off) return true;
            foreach (var name in new[] { "_DoubleSidedEnable", "_TwoSided", "_DoubleSided", "_DoubleSidedMode" })
                if (m.HasProperty(name) && m.GetFloat(name) > 0.5f) return true;
            return false;
        }

        internal int[] FaceOwners()
        {
            if (vertexRenderer == null || vertexRenderer.Length != positions.Length) return null;
            var owners = new int[indices.Length / 3];
            for (int f = 0; f < owners.Length; ++f) {
                int a = vertexRenderer[indices[f * 3]], b = vertexRenderer[indices[f * 3 + 1]], c = vertexRenderer[indices[f * 3 + 2]];
                owners[f] = a >= 0 && a == b && a == c ? a : -1;
            }
            return owners;
        }

        static void TriangulateCaptureQuads(Mesh mesh)
        {
            for (int sub = 0; sub < mesh.subMeshCount; ++sub)
                if (mesh.GetTopology(sub) == MeshTopology.Quads)
                    mesh.SetIndices(MeshFaces.Triangles(mesh, sub), MeshTopology.Triangles, sub, false);
        }

        /// <summary>
        /// Drops connected pieces that are too small or too rod-like to matter: a piece
        /// whose extent is under minSize × capture diagonal, or whose CROSS-SECTION — the
        /// two smaller of its three extents along its own principal axes — is under
        /// minRodVoxels voxel cells (a cell = the capture's largest side / resolution,
        /// the grid the voxel remesh runs on). Pipes, cables, railings and bolts go; a
        /// sheet of any thickness (a gate leaf, a glass pane, a decal) is one thin
        /// extent, not two, and stays. 0 disables either test. Pieces are the connected
        /// components of the position-welded triangle graph, so a pipe goes even when it
        /// shares a mesh with the wall. Vertices are compacted; the capture diagonal is
        /// kept so later fractions stay relative to the original model. Returns false
        /// (and changes nothing) when every piece would go.
        /// </summary>
        public bool FilterSmallParts(float minSize, float minRodVoxels, int resolution, out int removedSmall, out int removedThin)
        {
            removedSmall = removedThin = 0;
            var cls = ClassifyParts(minSize, minRodVoxels, resolution);
            if (cls == null) return true;
            int faceCount = indices.Length / 3, dropped = 0;
            foreach (var c in cls) if (c != PartKept) ++dropped;
            if (dropped == 0) return true;
            if (dropped == faceCount) return false;
            // Pieces are counted once each: a component's faces all carry the same class,
            // and a component is identified by its root slot below.
            var slot = WeldSlots(out int slotCount);
            var components = ComponentForest(slot, slotCount);
            var counted = new HashSet<int>();
            for (int f = 0; f < faceCount; ++f) {
                if (cls[f] == PartKept) continue;
                int root = components.Find(slot[indices[f * 3]]);
                if (!counted.Add(root)) continue;
                if (cls[f] == PartSmall) ++removedSmall; else ++removedThin;
            }
            var keptFaces = new List<int>(faceCount);
            for (int f = 0; f < faceCount; ++f)
                if (cls[f] == PartKept) keptFaces.Add(f);
            KeepFaces(keptFaces);
            return true;
        }

        // Compacts the faces to those kept, in the order given, then the vertices to those the faces use.
        void KeepFaces(List<int> keptFaces)
        {
            int vertexCount = positions.Length;
            var remap = new int[vertexCount];
            for (int i = 0; i < vertexCount; ++i) remap[i] = -1;
            int next = 0;
            var newIndices = new int[keptFaces.Count * 3];
            var newFaceMaterials = new int[keptFaces.Count];
            var newFaceLightmaps = new int[keptFaces.Count];
            for (int k = 0; k < keptFaces.Count; ++k) {
                int f = keptFaces[k];
                for (int c = 0; c < 3; ++c) {
                    int v = indices[f * 3 + c];
                    if (remap[v] < 0) remap[v] = next++;
                    newIndices[k * 3 + c] = remap[v];
                }
                newFaceMaterials[k] = faceMaterials[f];
                newFaceLightmaps[k] = faceLightmaps[f];
            }
            T[] Compact<T>(T[] source) {
                if (source == null) return null;
                var result = new T[next];
                for (int i = 0; i < vertexCount; ++i) if (remap[i] >= 0) result[remap[i]] = source[i];
                return result;
            }
            positions = Compact(positions); normals = Compact(normals); tangents = Compact(tangents);
            uv = Compact(uv); uv2 = Compact(uv2); colors = Compact(colors); vertexRenderer = Compact(vertexRenderer);
            indices = newIndices; faceMaterials = newFaceMaterials; faceLightmaps = newFaceLightmaps;
        }

        static Matrix4x4 NormalTransform(Matrix4x4 transform)
        {
            for(int i=0;i<16;++i)
                if(float.IsNaN(transform[i]) || float.IsInfinity(transform[i]))
                    throw new InvalidOperationException("Nonfinite source transform.");
            var inverse=transform.inverse;
            if(inverse==Matrix4x4.zero) throw new InvalidOperationException("Singular source transform.");
            for(int i=0;i<16;++i)
                if(float.IsNaN(inverse[i]) || float.IsInfinity(inverse[i]))
                    throw new InvalidOperationException("Source inverse is not representable.");
            return inverse.transpose;
        }

        // FilterSmallParts replaces streams rather than editing their elements.
        // A separate wrapper therefore preserves the pre-filter donor without
        // duplicating texture pixels or the unchanged vertex streams.
        internal RemeshSource CopyForFiltering()
        {
            var copy = (RemeshSource)MemberwiseClone();
            copy.lightmaps = null;
            return copy;
        }

        /// <summary>This snapshot with the faces that reach into a box of its space, the box of each held against it: every face
        /// there is one of them. Where nothing reaches into it one face stays, for a tree to be built of.</summary>
        internal RemeshSource Near(Bounds box)
        {
            Vector3 low = box.min, high = box.max;
            var kept = new List<int>();
            for (int f = 0; f < indices.Length / 3; ++f) {
                Vector3 a = positions[indices[f * 3]], b = positions[indices[f * 3 + 1]], c = positions[indices[f * 3 + 2]];
                Vector3 min = Vector3.Min(a, Vector3.Min(b, c)), max = Vector3.Max(a, Vector3.Max(b, c));
                if (min.x <= high.x && min.y <= high.y && min.z <= high.z && max.x >= low.x && max.y >= low.y && max.z >= low.z) kept.Add(f);
            }
            var near = CopyForFiltering();
            if (kept.Count == indices.Length / 3) return near;
            if (kept.Count == 0) kept.Add(0);
            near.KeepFaces(kept);
            return near;
        }

        /// <summary>Rebase an immutable donor snapshot into a hierarchy node's space.
        /// Keep that node's diagonal so projection distances retain their meaning.</summary>
        internal RemeshSource InSpace(Matrix4x4 transform, float nodeDiagonal)
        {
            var copy = CopyForFiltering();
            var normalTransform = NormalTransform(transform);
            float sign = transform.determinant < 0 ? -1 : 1;
            copy.positions = new Vector3[positions.Length];
            copy.normals = new Vector3[normals.Length];
            copy.tangents = new Vector4[tangents.Length];
            for (int i = 0; i < positions.Length; ++i) {
                copy.positions[i] = transform.MultiplyPoint3x4(positions[i]);
                var n = normalTransform.MultiplyVector(normals[i]).normalized;
                copy.normals[i] = n;
                var t = transform.MultiplyVector(new Vector3(tangents[i].x, tangents[i].y, tangents[i].z));
                t = (t - n * Vector3.Dot(n, t)).normalized;
                copy.tangents[i] = new Vector4(t.x, t.y, t.z, tangents[i].w * sign);
            }
            if (sign < 0) {
                copy.indices = (int[])indices.Clone();
                for (int i = 0; i < copy.indices.Length; i += 3) {
                    copy.indices[i + 1] = indices[i + 2];
                    copy.indices[i + 2] = indices[i + 1];
                }
            }
            copy.rendererToSpace = Array.ConvertAll(rendererToSpace, matrix => transform * matrix);
            copy.groundNormal = normalTransform.MultiplyVector(groundNormal).normalized;
            copy.diagonal = nodeDiagonal;
            return copy;
        }

        // Assemble the root donor from the already read hierarchy captures. Surface
        // and lightmap references are shared; no second texture readback is needed.
        internal static RemeshSource Combine(IReadOnlyList<(RemeshSource source, Matrix4x4 toRoot)> captures, Vector3 groundNormal)
        {
            var positions = new List<Vector3>(); var normals = new List<Vector3>(); var tangents = new List<Vector4>();
            var uv = new List<Vector2>(); var uv2 = new List<Vector2>(); var colors = new List<Color>();
            var indices = new List<int>(); var faceMaterials = new List<int>(); var faceLightmaps = new List<int>();
            var materials = new List<Surface>(); var lightmaps = new List<LightmapRef>(); var warnings = new List<string>();
            var vertexRenderer = new List<int>(); var rendererToSpace = new List<Matrix4x4>(); var rendererLayer = new List<int>();
            bool hasColors = false;
            foreach (var capture in captures) {
                var part = capture.source.InSpace(capture.toRoot, capture.source.diagonal);
                int vertexOffset = positions.Count, materialOffset = materials.Count, lightmapOffset = lightmaps.Count, rendererOffset = rendererToSpace.Count;
                positions.AddRange(part.positions); normals.AddRange(part.normals); tangents.AddRange(part.tangents);
                uv.AddRange(part.uv); uv2.AddRange(part.uv2); colors.AddRange(part.colors); hasColors |= part.hasColors;
                foreach (int index in part.indices) indices.Add(vertexOffset + index);
                foreach (int material in part.faceMaterials) faceMaterials.Add(materialOffset + material);
                foreach (int lightmap in part.faceLightmaps) faceLightmaps.Add(lightmap < 0 ? -1 : lightmapOffset + lightmap);
                foreach (int renderer in part.vertexRenderer) vertexRenderer.Add(rendererOffset + renderer);
                materials.AddRange(part.materials); lightmaps.AddRange(part.lightmapRefs); warnings.AddRange(part.warnings);
                rendererToSpace.AddRange(part.rendererToSpace); rendererLayer.AddRange(part.rendererLayer);
            }
            if (indices.Count == 0) throw new InvalidOperationException("No source triangles found.");
            var bounds = new Bounds(positions[0], Vector3.zero);
            foreach (var position in positions) bounds.Encapsulate(position);
            return new RemeshSource { positions = positions.ToArray(), normals = normals.ToArray(), tangents = tangents.ToArray(),
                uv = uv.ToArray(), uv2 = uv2.ToArray(), colors = colors.ToArray(), hasColors = hasColors, indices = indices.ToArray(),
                faceMaterials = faceMaterials.ToArray(), faceLightmaps = faceLightmaps.ToArray(), materials = materials.ToArray(),
                lightmapRefs = lightmaps.ToArray(), warnings = warnings.ToArray(), vertexRenderer = vertexRenderer.ToArray(),
                rendererToSpace = rendererToSpace.ToArray(), rendererLayer = rendererLayer.ToArray(), diagonal = bounds.size.magnitude,
                groundNormal = groundNormal };
        }

        public const byte PartKept = 0, PartSmall = 1, PartRod = 2;

        /// <summary>
        /// The part filter's verdict per face without changing the capture: PartKept,
        /// PartSmall (extent under minSize × diagonal) or PartRod (cross-section under
        /// minRodVoxels cells). Null when both thresholds are 0 or the capture is empty.
        /// FilterSmallParts compacts by it.
        /// </summary>
        public byte[] ClassifyParts(float minSize, float minRodVoxels, int resolution)
        {
            var parts = minSize > 0 || minRodVoxels > 0 ? MeasureParts(CancellationToken.None) : null;
            if (parts == null) return null;
            var verdicts = parts.Verdicts(minSize, minRodVoxels, resolution);
            var cls = new byte[indices.Length / 3];
            for (int f = 0; f < cls.Length; ++f) cls[f] = verdicts[parts.ofVertex[indices[f * 3]]];
            return cls;
        }

        /// <summary>The connected pieces of a capture and their measures, which no limit of the part filter changes: found once,
        /// they are held against any limits (<see cref="Verdicts"/>). The Scene highlight paints from this.</summary>
        internal sealed class Parts
        {
            /// <summary>The piece of each vertex, numbered as they come.</summary>
            internal int[] ofVertex;
            /// <summary>How many faces a piece has.</summary>
            internal int[] faces;
            /// <summary>A piece's extents along its own principal axes, the largest first.</summary>
            internal Vector3[] extents;
            /// <summary>The whole capture: its diagonal and its longest side.</summary>
            internal float diagonal, longestSide;

            /// <summary>PartKept, PartSmall or PartRod for each piece; a limit of 0 holds nothing against it.</summary>
            internal byte[] Verdicts(float minSize, float minRodVoxels, int resolution)
            {
                float cell = longestSide / Mathf.Max(1, resolution);
                float rodLimit = minRodVoxels * cell;
                var verdicts = new byte[extents.Length];
                for (int part = 0; part < verdicts.Length; ++part) {
                    bool small = minSize > 0 && extents[part].magnitude < minSize * diagonal;
                    bool rod = !small && rodLimit > 0 && extents[part].y < rodLimit;
                    verdicts[part] = small ? PartSmall : rod ? PartRod : PartKept;
                }
                return verdicts;
            }
        }

        /// <summary>The connected pieces of this capture; null when it is empty. Plain data: safe on a worker.</summary>
        internal Parts MeasureParts(CancellationToken token)
        {
            int vertexCount = positions.Length, faceCount = indices.Length / 3;
            if (vertexCount == 0 || faceCount == 0) return null;
            Vector3 boundsMin = positions[0], boundsMax = positions[0];
            foreach (var p in positions) { boundsMin = Vector3.Min(boundsMin, p); boundsMax = Vector3.Max(boundsMax, p); }
            var extent = boundsMax - boundsMin;
            token.ThrowIfCancellationRequested();
            var slot = WeldSlots(out int slotCount);
            token.ThrowIfCancellationRequested();
            var components = ComponentForest(slot, slotCount);
            token.ThrowIfCancellationRequested();
            var partOf = new int[slotCount];
            for (int i = 0; i < slotCount; ++i) partOf[i] = -1;
            var counted = new bool[slotCount];
            var ofVertex = new int[vertexCount]; var members = new List<List<Vector3>>();
            for (int i = 0; i < vertexCount; ++i) {
                int root = components.Find(slot[i]);
                if (partOf[root] < 0) { partOf[root] = members.Count; members.Add(new List<Vector3>()); }
                ofVertex[i] = partOf[root];
                if (counted[slot[i]]) continue;  // one point per welded position
                counted[slot[i]] = true;
                members[ofVertex[i]].Add(positions[i]);
            }
            var faces = new int[members.Count];
            for (int f = 0; f < faceCount; ++f) ++faces[ofVertex[indices[f * 3]]];
            var extents = new Vector3[members.Count];
            for (int part = 0; part < extents.Length; ++part) {
                token.ThrowIfCancellationRequested();
                extents[part] = PrincipalExtents(members[part]);
            }
            return new Parts { ofVertex = ofVertex, faces = faces, extents = extents, diagonal = diagonal,
                longestSide = Mathf.Max(extent.x, Mathf.Max(extent.y, extent.z)) };
        }

        // Weld by exact position so split-normal / UV-seam duplicates share a slot.
        int[] WeldSlots(out int slotCount) => MeshGeometry.WeldPositions(positions, out slotCount);

        // Union-find over the welded slots joined by the triangles.
        DisjointSet ComponentForest(int[] slot, int slotCount)
        {
            var components = new DisjointSet(slotCount);
            for (int f = 0; f * 3 + 2 < indices.Length; ++f) {
                components.Union(slot[indices[f * 3]], slot[indices[f * 3 + 1]]);
                components.Union(slot[indices[f * 3]], slot[indices[f * 3 + 2]]);
            }
            return components;
        }

        /// <summary>
        /// The extents of a point set along its own principal axes (covariance
        /// eigenvectors), largest first — a pipe lying diagonally reads as long × thin ×
        /// thin here where its axis-aligned bounds would read as fat.
        /// </summary>
        internal static Vector3 PrincipalExtents(List<Vector3> points) =>
            MeshGeometry.PrincipalExtents(points, out _);

        /// <summary>
        /// One box per captured renderer, measured over that renderer's (filtered)
        /// vertices along the renderer's own axes and placed back in capture space —
        /// the authored bounding box carried by the transform, not an axis-aligned box
        /// in the root's frame. Flat renderers get a minimal thickness. All boxes merged
        /// into one outward-wound mesh.
        /// </summary>
        public RemeshNative.IndexedMesh OrientedBoxes()
        {
            int renderers = rendererToSpace.Length;
            var mins = new Vector3[renderers]; var maxs = new Vector3[renderers]; var any = new bool[renderers];
            var toLocal = new Matrix4x4[renderers];
            for (int r = 0; r < renderers; ++r) toLocal[r] = rendererToSpace[r].inverse;
            for (int i = 0; i < positions.Length; ++i) {
                int r = vertexRenderer[i];
                var local = toLocal[r].MultiplyPoint3x4(positions[i]);
                if (!any[r]) { any[r] = true; mins[r] = local; maxs[r] = local; }
                else { mins[r] = Vector3.Min(mins[r], local); maxs[r] = Vector3.Max(maxs[r], local); }
            }
            var vertices = new List<Vector3>(); var tris = new List<int>();
            int[] faces = { 0,2,1, 0,3,2, 4,5,6, 4,6,7, 0,1,5, 0,5,4, 3,7,6, 3,6,2, 0,4,7, 0,7,3, 1,2,6, 1,6,5 };
            for (int r = 0; r < renderers; ++r) {
                if (!any[r]) continue;
                Vector3 mn = mins[r], mx = maxs[r];
                // A flat renderer (plaza, road sheet, decal) would give a zero-thickness box:
                // degenerate side faces and two z-fighting sheets. Pad any axis under 0.4% of
                // the largest side to that, centred on the true extent.
                var size = mx - mn;
                float minSide = Mathf.Max(size.x, Mathf.Max(size.y, size.z)) * 0.004f;
                for (int axis = 0; axis < 3; ++axis) {
                    if (size[axis] >= minSide) continue;
                    float centre = (mn[axis] + mx[axis]) * 0.5f;
                    mn[axis] = centre - minSide * 0.5f; mx[axis] = centre + minSide * 0.5f;
                }
                int baseIndex = vertices.Count;
                var m = rendererToSpace[r];
                vertices.Add(m.MultiplyPoint3x4(new Vector3(mn.x, mn.y, mn.z))); vertices.Add(m.MultiplyPoint3x4(new Vector3(mx.x, mn.y, mn.z)));
                vertices.Add(m.MultiplyPoint3x4(new Vector3(mx.x, mx.y, mn.z))); vertices.Add(m.MultiplyPoint3x4(new Vector3(mn.x, mx.y, mn.z)));
                vertices.Add(m.MultiplyPoint3x4(new Vector3(mn.x, mn.y, mx.z))); vertices.Add(m.MultiplyPoint3x4(new Vector3(mx.x, mn.y, mx.z)));
                vertices.Add(m.MultiplyPoint3x4(new Vector3(mx.x, mx.y, mx.z))); vertices.Add(m.MultiplyPoint3x4(new Vector3(mn.x, mx.y, mx.z)));
                bool mirrored = m.determinant < 0;
                for (int i = 0; i < 36; i += 3) {
                    tris.Add(baseIndex + faces[i]);
                    tris.Add(baseIndex + faces[mirrored ? i + 2 : i + 1]);
                    tris.Add(baseIndex + faces[mirrored ? i + 1 : i + 2]);
                }
            }
            if (tris.Count == 0) return null;
            return new RemeshNative.IndexedMesh { positions = vertices.ToArray(), indices = tris.ToArray() }.PrepareChannels();
        }

        /// <summary>
        /// The renderers a capture of root contributes, in hierarchy order: enabled
        /// MeshRenderers with a mesh and SkinnedMeshRenderers, minus LODGroup levels above
        /// LOD0, collision nodes (`_COL`, `_COL_Hull{N}`, … on the node or the mesh asset)
        /// and, with lod0Only, `Name_LOD1`-and-higher names on either. The weld and the
        /// keep-hierarchy node list both come from here, so they agree by construction.
        /// </summary>
        internal static List<Renderer> CollectRenderers(GameObject root, bool lod0Only)
        {
            var result = new List<Renderer>();
            UiJob.RunToEnd(CollectRendererSteps(root, lod0Only, result).GetEnumerator());
            return result;
        }

        /// <summary><see cref="CollectRenderers"/> a LODGroup or a renderer a step, into <paramref name="result"/>: a
        /// level root's 18,493 renderers in one call held the editor 150–180 ms.</summary>
        internal static IEnumerable<bool> CollectRendererSteps(GameObject root, bool lod0Only, List<Renderer> result)
        {
            var excluded = new HashSet<Renderer>();
            foreach (var group in root.GetComponentsInChildren<LODGroup>()) {
                // Deleted since the frame before: a reading over frames goes on without it.
                if (group) ExcludeLowerLods(group, excluded);
                yield return true;
            }
            if (!root) yield break;   // deleted whole meanwhile: there is nothing left to collect
            foreach (var renderer in root.GetComponentsInChildren<Renderer>()) {
                if (Collected(renderer, excluded, lod0Only)) result.Add(renderer);
                yield return true;
            }
        }

        // The renderers only the lower levels of a LODGroup show.
        static void ExcludeLowerLods(LODGroup group, HashSet<Renderer> excluded)
        {
            var lods = group.GetLODs();
            var first = new HashSet<Renderer>(lods.Length > 0 ? lods[0].renderers : Array.Empty<Renderer>());
            for (int l = 1; l < lods.Length; ++l)
                foreach (var r in lods[l].renderers) if (!first.Contains(r)) excluded.Add(r);
        }

        static bool Collected(Renderer renderer, HashSet<Renderer> excluded, bool lod0Only)
        {
            if (!renderer || !renderer.enabled || excluded.Contains(renderer)) return false;
            var mesh = MeshOf(renderer);
            if (!mesh) return false;
            if (MeshNaming.IsCollision(renderer.name) || MeshNaming.IsCollision(mesh.name)) return false;
            return !(lod0Only && (IsHigherLodName(renderer.name) || IsHigherLodName(mesh.name)));
        }

        /// <summary>The mesh a renderer shows; null for one that shows none, or is of another kind (a line, particles).</summary>
        internal static Mesh MeshOf(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer skin) return skin.sharedMesh;
            return renderer is MeshRenderer && renderer.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
        }

        // Repo LOD naming is Name_LOD{N} (see the LOD/collision naming rule); anything
        // above LOD0 is a coarser duplicate of what LOD0 already captures.
        /// <summary>
        /// Every renderer the game would draw as a shadow caster in the loaded scenes:
        /// enabled, active, casting shadows, LOD0 of its LODGroup, no collision names —
        /// the same filters as CollectRenderers, over all scene roots. The Beauty bake
        /// casts its shadow rays against these so a neighbouring building, a canopy or
        /// a sibling keep-hierarchy node shadows the source as it does in the game.
        /// A LODGroup or a renderer a step, into <paramref name="result"/>.
        /// </summary>
        /// <param name="includeHigherLods">Keep the renderers only a LODGroup's lower levels show (left out by
        /// default: the scene is lit as LOD0 shows it).</param>
        internal static IEnumerable<bool> CollectSceneShadowCasterSteps(List<Renderer> result, bool includeHigherLods = false)
        {
            var excluded = new HashSet<Renderer>();
            var groups = includeHigherLods ? Array.Empty<LODGroup>() : Object.FindObjectsByType<LODGroup>(FindObjectsSortMode.None);
            foreach (var group in groups) {
                if (group) ExcludeLowerLods(group, excluded);
                yield return true;
            }
            foreach (var renderer in Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None)) {
                if (renderer && renderer.gameObject.activeInHierarchy && renderer.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.Off &&
                    Collected(renderer, excluded, lod0Only: false)) result.Add(renderer);
                yield return true;
            }
        }

        internal static bool IsHigherLodName(string name) => MeshNaming.LodIndex(name) > 0;

        /// <summary><see cref="CollectSceneShadowCasterSteps"/> in one call.</summary>
        internal static List<Renderer> CollectSceneShadowCasters(bool includeHigherLods = false)
        {
            var result = new List<Renderer>();
            foreach (bool _ in CollectSceneShadowCasterSteps(result, includeHigherLods)) { /* every step at once */ }
            return result;
        }

        /// <summary>How much texture a capture may read back.</summary>
        internal sealed class TextureBudget
        {
            internal const long Limit = 512L * 1024 * 1024;
            long taken;

            /// <summary>Counts a texture in; false where it does not fit, and then it takes nothing: a smaller one after it may.</summary>
            internal bool Take(long bytes)
            {
                if (taken + bytes > Limit) return false;
                taken += bytes;
                return true;
            }
        }

        // The materials and textures of one capture.
        sealed class Reader
        {
            readonly SharedReads reads;
            // The textures this capture reads, and their size: the limit holds for a capture, also for textures another one read.
            readonly HashSet<(Texture, bool, bool, bool, RemeshNormalFrame.Mode)> counted = new HashSet<(Texture, bool, bool, bool, RemeshNormalFrame.Mode)>();
            readonly TextureBudget textures = new TextureBudget();
            readonly bool asyncTextures, readNormals, readAO;
            readonly RemeshNormalFrame.Mode fallbackNormalFrameMode;
            public Reader(SharedReads reads, RemeshSettings aoSettings, bool asynchronous)
            {
                this.reads = reads;
                asyncTextures = asynchronous || aoSettings != null;
                readNormals = aoSettings == null || aoSettings.sourceAO.normalMap;
                readAO = aoSettings == null || aoSettings.multiplySourceAO;
                // Unknown custom shaders use the active pipeline's convention. HDRP
                // and other pipelines fall back to Built-in; their custom normal
                // encodings cannot be inferred from a texture property name.
                var pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
                fallbackNormalFrameMode = pipeline && pipeline.GetType().FullName == "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset"
                    ? RemeshNormalFrame.Mode.Urp : RemeshNormalFrame.Mode.BuiltIn;
            }
            public readonly List<string> warnings = new List<string>();
            // Materials on shaders other than Standard / URP Lit, grouped by shader: one
            // summary line per capture instead of one warning per material.
            readonly Dictionary<string, List<string>> genericShaders = new Dictionary<string, List<string>>();
            public void FlushWarnings()
            {
                if (genericShaders.Count == 0) return;
                int count = 0; var parts = new List<string>();
                foreach (var pair in genericShaders) {
                    count += pair.Value.Count;
                    parts.Add("'" + pair.Key + "' (" + string.Join(", ", pair.Value) + ")");
                }
                warnings.Add(count + " material(s) use shaders other than Standard or URP/Lit; baking base colour, normal, occlusion and emission from common property names: " +
                    string.Join("; ", parts) + ".");
                genericShaders.Clear();
            }
            public Surface ReadAoSurface(Material material, bool hasUv)
            {
                string normal = material ? First(material, "_BumpMap", "_NormalMap") : null;
                return new Surface {
                    color = new Map(), metal = new Map(), emission = new Map(),
                    normal = readNormals && hasUv && normal != null ? ReadMap(material, normal, false, true) : new Map(),
                    ao = readAO && hasUv && material ? ReadMap(material, "_OcclusionMap", false) : new Map(),
                    tint = Color.white, normalScale = material ? FloatOr(material, 1, "_BumpScale", "_NormalScale") : 1,
                    normalFrameMode = NormalFrameMode(material),
                    aoStrength = material ? FloatOr(material, 1, "_OcclusionStrength") : 1,
                    twoSided = material && IsTwoSided(material)
                };
            }

            public Surface ReadSurface(Material m)
            {
                string shaderName = m.shader ? m.shader.name : "<missing shader>";
                bool urp = shaderName == "Universal Render Pipeline/Lit";
                if (!urp && shaderName != "Standard") return ReadGenericSurface(m, shaderName);
                if ((urp && m.GetFloat("_Surface") != 0) || (!urp && m.GetFloat("_Mode") != 0) || m.IsKeywordEnabled("_ALPHATEST_ON"))
                    warnings.Add(m.name + ": transparency/alpha clipping is ignored; the result is opaque.");
                if (m.IsKeywordEnabled("_DETAIL_MULX2") || m.IsKeywordEnabled("_DETAIL_SCALED") || m.IsKeywordEnabled("_PARALLAXMAP"))
                    warnings.Add(m.name + ": detail and parallax layers are not baked.");
                bool specular = urp && m.HasProperty("_WorkflowMode") && m.GetFloat("_WorkflowMode") == 0;
                if (specular) warnings.Add(m.name + ": specular workflow is baked as non-metallic.");
                string color = urp ? "_BaseMap" : "_MainTex";
                bool metal = !specular && m.IsKeywordEnabled(urp ? "_METALLICSPECGLOSSMAP" : "_METALLICGLOSSMAP");
                var surface = new Surface {
                    color = ReadMap(m, color, true), normal = ReadMap(m, "_BumpMap", false, true, m.IsKeywordEnabled("_NORMALMAP")),
                    metal = ReadMap(m, "_MetallicGlossMap", false, false, metal), ao = ReadMap(m, "_OcclusionMap", false),
                    emission = ReadMap(m, EmissionMapProperty, true, false, m.IsKeywordEnabled("_EMISSION"), true),
                    tint = m.GetColor(urp ? "_BaseColor" : "_Color").linear,
                    emissionTint = m.IsKeywordEnabled("_EMISSION") ? m.GetColor("_EmissionColor").linear : Color.black,
                    metallic = specular ? 0 : m.GetFloat("_Metallic"),
                    smoothness = m.GetFloat(urp ? "_Smoothness" : (metal || m.IsKeywordEnabled("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A") ? "_GlossMapScale" : "_Glossiness")),
                    normalScale = m.GetFloat("_BumpScale"), aoStrength = m.GetFloat("_OcclusionStrength"),
                    normalFrameMode = urp ? RemeshNormalFrame.Mode.Urp : RemeshNormalFrame.Mode.BuiltIn,
                    smoothnessFromAlbedo = m.IsKeywordEnabled("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A"),
                    twoSided = IsTwoSided(m)
                };
                ShareBaseTransform(surface);
                return surface;
            }

            // Any other shader: bake what the common property names expose (base colour,
            // tangent-space normal, scalar metallic/smoothness, occlusion, emission) and
            // say so, instead of refusing the whole model.
            Surface ReadGenericSurface(Material m, string shaderName)
            {
                if (!genericShaders.TryGetValue(shaderName, out var names)) genericShaders[shaderName] = names = new List<string>();
                names.Add(m.name);
                string color = First(m, "_BaseMap", "_MainTex", "_BaseColorMap", "_AlbedoMap", "_Albedo");
                string normal = First(m, "_BumpMap", "_NormalMap");
                bool emissive = m.HasProperty("_EmissionColor") && (m.IsKeywordEnabled("_EMISSION") || m.HasProperty(EmissionMapProperty) && m.GetTexture(EmissionMapProperty));
                var surface = new Surface {
                    color = color != null ? ReadMap(m, color, true) : new Map(),
                    normal = normal != null ? ReadMap(m, normal, false, true) : new Map(),
                    metal = new Map(), ao = ReadMap(m, "_OcclusionMap", false),
                    emission = emissive ? ReadMap(m, EmissionMapProperty, true, false, true, true) : new Map(),
                    tint = ColorOr(m, Color.white, "_BaseColor", "_Color").linear,
                    emissionTint = emissive ? m.GetColor("_EmissionColor").linear : Color.black,
                    metallic = FloatOr(m, 0, "_Metallic"), smoothness = FloatOr(m, 0.5f, "_Smoothness", "_Glossiness"),
                    normalScale = FloatOr(m, 1, "_BumpScale", "_NormalScale"), aoStrength = FloatOr(m, 1, "_OcclusionStrength"),
                    normalFrameMode = NormalFrameMode(m),
                    twoSided = IsTwoSided(m)
                };
                // Unknown shaders get no shared base transform: each map keeps the tiling
                // and offset its own property carries (Read captured them), since nothing
                // says this shader samples everything through the base map's ST.
                return surface;
            }

            RemeshNormalFrame.Mode NormalFrameMode(Material material)
            {
                string shader = material && material.shader ? material.shader.name : "";
                if (shader == "Universal Render Pipeline/Lit") return RemeshNormalFrame.Mode.Urp;
                if (shader == "Standard" || shader == "Standard (Specular setup)") return RemeshNormalFrame.Mode.BuiltIn;
                return fallbackNormalFrameMode;
            }

            // Standard and URP/Lit sample these maps with the base UV transform.
            static void ShareBaseTransform(Surface surface)
            {
                foreach (var map in new[] { surface.normal, surface.metal, surface.ao, surface.emission }) {
                    map.scale = surface.color.scale; map.offset = surface.color.offset;
                }
            }
            static string First(Material m, params string[] names)
            {
                foreach (var name in names) if (m.HasProperty(name) && m.GetTexture(name)) return name;
                foreach (var name in names) if (m.HasProperty(name)) return name;
                return null;
            }
            static Color ColorOr(Material m, Color fallback, params string[] names)
            {
                foreach (var name in names) if (m.HasProperty(name)) return m.GetColor(name);
                return fallback;
            }
            static float FloatOr(Material m, float fallback, params string[] names)
            {
                foreach (var name in names) if (m.HasProperty(name)) return m.GetFloat(name);
                return fallback;
            }
            static async Task PopulatePixels(Image image, Task<Color32[]> readback)
            {
                image.pixels = await readback;
            }

            static async Task PopulateHdrPixels(Image image, Task<Color[]> readback)
            {
                image.hdrPixels = await readback;
            }

            Map ReadMap(Material material, string property, bool color, bool normal = false, bool enabled = true, bool hdr = false)
            {
                var map = new Map();
                var texture = enabled && material.HasProperty(property) ? material.GetTexture(property) : null;
                if (material.HasProperty(property)) { map.scale = material.GetTextureScale(property); map.offset = material.GetTextureOffset(property); }
                if (!texture) return map;
                if (!(texture is Texture2D)) {
                    warnings.Add(material.name + "." + property + ": only 2D textures are baked; '" + texture.name + "' is skipped.");
                    return map;
                }
                map.scale = material.GetTextureScale(property); map.offset = material.GetTextureOffset(property);
                var normalMode = normal ? NormalFrameMode(material) : RemeshNormalFrame.Mode.BuiltIn;
                var key = (texture, color, normal, hdr, normalMode);
                if (!counted.Contains(key) && !textures.Take((long)texture.width * texture.height * (hdr ? 16 : 4)))
                    throw new LeftOutException("Source texture readback exceeds 512 MiB. Process the model in smaller groups.", TextureLimitReason);
                if (!reads.images.TryGetValue(key, out var image)) {
                    var blit = reads.blit;
                    blit.SetFloat("_HDR", hdr ? 1 : 0);
                    blit.SetFloat("_DecodeNormal", normal ? 1 : 0); blit.SetFloat("_ColorMap", color ? 1 : 0);
                    blit.SetFloat("_NormalConvention", (float)normalMode);
                    image = new Image { srgb = color && !hdr, normalReadback = normal, width = texture.width, height = texture.height,
                        wrapU = texture.wrapModeU, wrapV = texture.wrapModeV };
                    if (asyncTextures && SystemInfo.supportsAsyncGPUReadback) {
                        reads.pending.Add(hdr
                            ? PopulateHdrPixels(image, GpuReadback.ReadColorsAsync(texture, texture.width, texture.height, blit))
                            : PopulatePixels(image, GpuReadback.ReadPixels32Async(texture, texture.width, texture.height, blit)));
                    }
                    else {
                        var copy = GpuReadback.Read(texture, texture.width, texture.height, hdr, blit);
                        if (!copy) throw new InvalidOperationException(material.name + "." + property + ": GPU readback of '" + texture.name + "' failed.");
                        try { if (hdr) image.hdrPixels = copy.GetPixels(); else image.pixels = copy.GetPixels32(); }
                        finally { Object.DestroyImmediate(copy); }
                    }
                    reads.images.Add(key, image);
                }
                counted.Add(key);
                map.image = image;
                return map;
            }
        }
    }
}
