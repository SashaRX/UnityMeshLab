// RemeshSource.Capture.cs: reading the source. Unity's objects are read on the main thread, a call or a submesh a step, as
// the arrays they give; what is worked out of the arrays (each vertex in the capture's space, the parts joined, the bounds)
// is plain data and runs on a worker where the caller can wait for one.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    internal sealed partial class RemeshSource
    {
        /// <summary>The whole subtree under root welded into one snapshot in root-local space.</summary>
        public static RemeshSource Capture(GameObject root, bool lod0Only)
        {
            if (!root) throw new ArgumentException("Select a model in the Hierarchy first.");
            return Capture(Matrix4x4.identity, CollectRenderers(root, lod0Only), captureRoot: root.transform);
        }

        /// <summary>
        /// Snapshot of the given renderers. With captureRoot, worldToSpace maps
        /// root-local coordinates to capture space; otherwise it maps world coordinates.
        /// Returns null when they contribute no triangles, or only ones at one point, and
        /// required is false; throws otherwise. <paramref name="leftOut"/> takes the meshes skipped whole. With
        /// <paramref name="geometryOnly"/> the points, the faces and whose they are, and no other channel (null).
        /// All in one call: a large model holds the editor, <see cref="CaptureAsync"/> does not.
        /// </summary>
        public static RemeshSource Capture(Matrix4x4 worldToSpace, IList<Renderer> renderers, bool required = true,
            bool geometryOnly = false, bool aoOnly = false, RemeshSettings aoReadbackSettings = null, bool asyncTextures = false,
            Transform captureRoot = null, List<LeftOutMesh> leftOut = null)
        {
            using var reads = new SharedReads();
            var reading = new Reading(worldToSpace, renderers, reads, new Reader(reads, aoOnly ? aoReadbackSettings : null, asyncTextures)) {
                required = required, geometryOnly = geometryOnly, aoOnly = aoOnly, captureRoot = captureRoot, leftOut = leftOut ?? new List<LeftOutMesh>() };
            foreach (bool _ in reading.Steps()) { /* every step at once */ }
            return reading.Join(CancellationToken.None);
        }

        /// <summary>
        /// The same snapshot for a bake, read a few ms a frame and joined on a worker. The textures are still on their way when
        /// it ends (<see cref="TextureReadbacks"/>). Captures over one <paramref name="reads"/> share what they read.
        /// </summary>
        internal static async Task<RemeshSource> CaptureAsync(Matrix4x4 worldToSpace, IList<Renderer> renderers, bool required,
            Transform captureRoot, List<LeftOutMesh> leftOut, SharedReads reads, CancellationToken token)
        {
            var reading = new Reading(worldToSpace, renderers, reads, new Reader(reads, null, true)) {
                required = required, captureRoot = captureRoot, leftOut = leftOut };
            return await WholeAsync(reading, reads, token);
        }

        /// <summary>
        /// A model in its root's frame for a bake over it, read as <see cref="CaptureAsync"/> reads a part. For a bake of the
        /// occlusion <paramref name="ao"/> says which maps are read; null: the look of every surface.
        /// </summary>
        internal static async Task<RemeshSource> CaptureModelAsync(Transform root, IList<Renderer> renderers, RemeshSettings ao, CancellationToken token)
        {
            using var reads = new SharedReads();
            var reading = new Reading(Matrix4x4.identity, renderers, reads, new Reader(reads, ao, true)) {
                required = true, aoOnly = ao != null, captureRoot = root, leftOut = new List<LeftOutMesh>() };
            return await WholeAsync(reading, reads, token);
        }

        /// <summary>
        /// The points and faces of the given renderers for a look at them, in <paramref name="captureRoot"/>'s space: read in
        /// <paramref name="steps"/> on the main thread, a call or a submesh a step, then joined by what this answers, on any
        /// thread. As <see cref="Capture(Matrix4x4, IList{Renderer}, bool, bool, bool, RemeshSettings, bool, Transform, List{LeftOutMesh})"/>
        /// it gives null, or throws where they are <paramref name="required"/>, when there is nothing to look at.
        /// </summary>
        internal static Func<CancellationToken, RemeshSource> GeometryReading(IList<Renderer> renderers, Transform captureRoot, bool required,
            SharedReads reads, out IEnumerable<bool> steps)
        {
            var reading = new Reading(Matrix4x4.identity, renderers, reads, new Reader(reads, null, false)) {
                required = required, geometryOnly = true, captureRoot = captureRoot, leftOut = new List<LeftOutMesh>() };
            steps = reading.Steps();
            return reading.Join;
        }

        static async Task<RemeshSource> WholeAsync(Reading reading, SharedReads reads, CancellationToken token)
        {
            foreach (bool _ in reading.Steps()) await reads.frame.Rest(token);
            return await Task.Run(() => reading.Join(token), token);
        }

        /// <summary>
        /// What the captures of one run read once, however many parts show it: the arrays of a mesh, the pixels of a texture.
        /// Main thread; disposed after the last capture.
        /// </summary>
        internal sealed class SharedReads : IDisposable
        {
            internal readonly RemeshFrameSlice frame = new RemeshFrameSlice();
            internal readonly Dictionary<Mesh, RawMesh> meshes = new Dictionary<Mesh, RawMesh>();
            internal readonly Dictionary<(Texture, bool, bool, bool, RemeshNormalFrame.Mode), Image> images =
                new Dictionary<(Texture, bool, bool, bool, RemeshNormalFrame.Mode), Image>();
            internal readonly List<Task> pending = new List<Task>();
            internal readonly Material blit;

            internal SharedReads()
            {
                var shader = Shader.Find("Hidden/MeshLab/RemeshReadback");
                if (!shader || !shader.isSupported) throw new InvalidOperationException("Remesh readback shader is unavailable.");
                blit = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }

            internal Task Readbacks => Task.WhenAll(pending);

            public void Dispose()
            {
                // Capture can fail before transferring Readbacks to its caller. Never
                // wait here: GPU callbacks release their textures even after failure.
                if (pending.Count > 0) _ = GpuReadback.ObserveFailure(Readbacks);
                Object.DestroyImmediate(blit);
            }
        }

        /// <summary>A mesh's arrays as Unity gives them, read from a copy of it. A channel the mesh has none of is null.</summary>
        internal sealed class RawMesh
        {
            internal Vector3[] positions, normals;
            internal Vector4[] tangents;
            internal Vector2[] uv, uv2;
            internal Color[] colors;
            internal int[][] triangles;   // per submesh; null for one without faces
            internal int submeshes, surfaceSubmeshes;
            internal bool hasUv0, draftUv;

            /// <summary>
            /// Reads <paramref name="mesh"/>, a copy this may change, and destroys it: its points and faces, and what they are
            /// drawn with unless <paramref name="geometryOnly"/>. A mesh without faces, or without a UV0 where
            /// <paramref name="needsUv0"/>, is read no further.
            /// </summary>
            internal IEnumerable<bool> Read(Mesh mesh, bool needsUv0, bool geometryOnly)
            {
                try {
                    // KeepQuads FBX imports still contain surfaces. Convert only this
                    // detached readable copy; imported meshes and settings stay intact.
                    TriangulateCaptureQuads(mesh);
                    submeshes = mesh.subMeshCount;
                    // Lines/points carry no surface area and remain excluded.
                    for (int sub = 0; sub < submeshes; ++sub)
                        if (mesh.GetTopology(sub) == MeshTopology.Triangles) ++surfaceSubmeshes;
                    if (surfaceSubmeshes == 0) yield break;
                    // Unity's normal/tangent recalculation tries every submesh,
                    // including lines. Empty those slots on the capture copy first.
                    for (int sub = 0; sub < submeshes; ++sub)
                        if (mesh.GetTopology(sub) != MeshTopology.Triangles)
                            mesh.SetIndices(Array.Empty<int>(), MeshTopology.Triangles, sub, false);
                    positions = mesh.vertices;
                    if (!geometryOnly) {
                        int count = mesh.vertexCount;
                        hasUv0 = UvTopology.HasFinalUv(mesh, 0) && mesh.uv.Length == count;
                        draftUv = MeshUvState.IsDraft(mesh);
                        if (!hasUv0 && needsUv0) yield break;
                        yield return true;
                        if (mesh.normals.Length != count) { mesh.RecalculateNormals(); yield return true; }
                        if (hasUv0 && mesh.tangents.Length != count) { mesh.RecalculateTangents(); yield return true; }
                        normals = mesh.normals;
                        yield return true;
                        tangents = WholeChannel(mesh.tangents, count); colors = WholeChannel(mesh.colors, count);
                        yield return true;
                        uv = hasUv0 ? mesh.uv : null; uv2 = WholeChannel(mesh.uv2, count);
                    }
                    yield return true;
                    triangles = new int[submeshes][];
                    for (int sub = 0; sub < submeshes; ++sub) {
                        if (mesh.GetTopology(sub) != MeshTopology.Triangles || mesh.GetIndexCount(sub) == 0) continue;
                        triangles[sub] = mesh.GetTriangles(sub);
                        yield return true;
                    }
                }
                finally { if (mesh) Object.DestroyImmediate(mesh); }
            }

            static T[] WholeChannel<T>(T[] channel, int count) => channel.Length == count ? channel : null;
        }

        /// <summary>One capture: <see cref="Steps"/> reads its renderers on the main thread, <see cref="Join"/> makes the snapshot on any.</summary>
        sealed class Reading
        {
            // A renderer that was read whole: its mesh, where it stands, and the surface of each submesh.
            sealed class Part
            {
                internal RawMesh mesh;
                internal Matrix4x4 transform, normalTransform;
                internal int layer, lightmap;
                internal int[] materials;
            }

            readonly Matrix4x4 worldToSpace;
            readonly IList<Renderer> renderers;
            readonly SharedReads reads;
            readonly Reader reader;
            readonly List<Part> parts = new List<Part>();
            readonly List<Surface> materials = new List<Surface>();
            readonly Dictionary<Material, int> materialIds = new Dictionary<Material, int>();
            readonly List<LightmapRef> lightmapRefs = new List<LightmapRef>();
            readonly Dictionary<(Texture2D, Texture2D, Vector4), int> lightmapIds = new Dictionary<(Texture2D, Texture2D, Vector4), int>();
            internal bool required, geometryOnly, aoOnly;
            internal Transform captureRoot;
            internal List<LeftOutMesh> leftOut;

            internal Reading(Matrix4x4 worldToSpace, IList<Renderer> renderers, SharedReads reads, Reader reader)
            {
                this.worldToSpace = worldToSpace; this.renderers = renderers; this.reads = reads; this.reader = reader;
            }

            // Material transfer samples the source's textures at its UV0; a shadow caster, a highlight and an occluder do not.
            bool NeedsUv0 => !geometryOnly && !aoOnly;

            internal IEnumerable<bool> Steps()
            {
                foreach (var renderer in renderers) {
                    // One hostile mesh (line submeshes, no UV0, an unreadable import)
                    // must cost its own exclusion, never the whole scene-block capture:
                    // every renderer is isolated, and recoverable offenders degrade to
                    // a warning + skip. A renderer counts once it was read whole, so one that
                    // fails halfway (a missing material on its second submesh) leaves nothing.
                    using var steps = Read(renderer).GetEnumerator();
                    while (Advance(steps, renderer)) yield return true;
                }
                reader.FlushWarnings();
            }

            bool Advance(IEnumerator<bool> steps, Renderer renderer)
            {
                try { return steps.MoveNext(); }
                catch (InvalidOperationException e) {
                    reader.warnings.Add(renderer.name + ": " + e.Message + " Skipped.");
                    leftOut.Add(new LeftOutMesh(renderer, (e as LeftOutException)?.reason ?? e.Message.TrimEnd('.')));
                    return false;
                }
            }

            IEnumerable<bool> Read(Renderer renderer)
            {
                // Deleted since the list was made, or, below, while its mesh was read: it is no longer part of the model.
                if (!renderer) yield break;
                RawMesh mesh;
                if (renderer is SkinnedMeshRenderer skin) {
                    mesh = new RawMesh();
                    foreach (bool step in mesh.Read(Posed(skin), NeedsUv0, geometryOnly)) yield return step;
                }
                else {
                    var shared = MeshOf(renderer);
                    if (!shared) yield break;
                    if (!reads.meshes.TryGetValue(shared, out mesh)) {
                        mesh = new RawMesh();
                        // An Instantiate clone of a Read/Write-disabled import carries no CPU data,
                        // but editor code can still read the imported asset; copy from that.
                        foreach (bool step in mesh.Read(MeshAccess.ReadableCopy(shared), NeedsUv0, geometryOnly)) yield return step;
                        reads.meshes.Add(shared, mesh);
                    }
                }
                if (!renderer || !Takes(renderer, mesh)) yield break;
                var transform = worldToSpace * (captureRoot ? PreviewSpace.LocalToRoot(renderer.transform, captureRoot)
                    : renderer.localToWorldMatrix);
                var part = new Part { mesh = mesh, transform = transform, normalTransform = NormalTransform(transform),
                    layer = renderer.gameObject.layer, materials = new int[mesh.submeshes] };
                var authored = renderer.sharedMaterials;
                for (int sub = 0; sub < mesh.submeshes; ++sub) {
                    if (mesh.triangles[sub] == null) continue;
                    if (!renderer) yield break;
                    part.materials[sub] = SurfaceOf(renderer, sub < authored.Length ? authored[sub] : null, mesh.hasUv0);
                    yield return true;
                }
                if (!renderer) yield break;
                // Last: a renderer left out for one of its materials asks for no lightmap to be read.
                part.lightmap = LightmapOf(renderer);
                parts.Add(part);
            }

            // A skinned source is baked at its current pose into a fresh runtime
            // mesh. BakeMesh bakes the LAST EVALUATED skinning, which in edit mode
            // can predate the current bone transforms — every part then lands at
            // its authored origin instead of its posed place, so the bone list is
            // reassigned first to mark the skinning dirty and force a re-evaluation.
            // The result stays in the renderer's local space with no transform
            // scale, and the shared path applies the transform exactly once,
            // like a static mesh under the same node.
            static Mesh Posed(SkinnedMeshRenderer skin)
            {
                var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                try {
                    SkinnedMeshPose.Bake(skin, mesh);
                    MeshUvState.SetDraft(mesh, MeshUvState.IsDraft(skin.sharedMesh));
                    if (skin.sharedMesh) mesh.name = skin.sharedMesh.name;
                    return mesh;
                }
                catch { Object.DestroyImmediate(mesh); throw; }
            }

            // Whether the renderer's mesh can be taken, with the words where it cannot or not all of it.
            bool Takes(Renderer renderer, RawMesh mesh)
            {
                if (mesh.surfaceSubmeshes == 0) {
                    reader.warnings.Add(renderer.name + ": no triangle or quad surface submeshes, skipped.");
                    leftOut.Add(new LeftOutMesh(renderer, NoSurfaceReason));
                    return false;
                }
                if (mesh.surfaceSubmeshes < mesh.submeshes)
                    reader.warnings.Add(renderer.name + ": " + (mesh.submeshes - mesh.surfaceSubmeshes) + " non-triangle submesh(es) skipped.");
                // A geometry-only capture (scene shadow casters, the Scene highlight)
                // needs positions and triangles alone: a mesh without UV0 casts
                // shadows in the game and keeps doing so here.
                if (!NeedsUv0) return true;
                if (!mesh.hasUv0) {
                    reader.warnings.Add(renderer.name + (mesh.draftUv
                        ? ": source UV0 is draft; unwrap before material transfer, skipped."
                        : ": no source UV0 for material transfer, skipped."));
                    leftOut.Add(new LeftOutMesh(renderer, mesh.draftUv ? DraftUvReason : NoUvReason));
                    return false;
                }
                if (mesh.tangents == null) throw new InvalidOperationException(renderer.name + " has no valid tangent frame.");
                return true;
            }

            // Beauty bakes sample the renderer's baked lightmap at its UV2;
            // only the reference is kept here (see ReadLightmaps).
            int LightmapOf(Renderer renderer)
            {
                int index = geometryOnly ? -1 : renderer.lightmapIndex;
                if (index < 0 || index >= LightmapSettings.lightmaps.Length) return -1;
                var data = LightmapSettings.lightmaps[index];
                if (data.lightmapColor == null) return -1;
                var key = (data.lightmapColor, data.lightmapDir, renderer.lightmapScaleOffset);
                if (!lightmapIds.TryGetValue(key, out int id)) {
                    id = lightmapRefs.Count;
                    lightmapRefs.Add(new LightmapRef { color = key.lightmapColor, direction = key.lightmapDir, scaleOffset = key.lightmapScaleOffset });
                    lightmapIds.Add(key, id);
                }
                return id;
            }

            int SurfaceOf(Renderer renderer, Material authored, bool hasUv0)
            {
                if (geometryOnly) {
                    // Geometry-only captures (the Scene highlight) never read materials
                    // or textures: one placeholder surface for every face.
                    if (materials.Count == 0) materials.Add(new Surface());
                    return 0;
                }
                if (!authored && !aoOnly) throw new LeftOutException(renderer.name + " has a missing material.", NoMaterialReason);
                if (aoOnly && (!authored || !hasUv0)) {
                    // AO geometry needs neither material nor UV. Only the
                    // source normal/AO maps require UV0; never sample them
                    // at a fabricated zero UV on a mesh without that stream.
                    materials.Add(reader.ReadAoSurface(authored, false));
                    return materials.Count - 1;
                }
                if (!materialIds.TryGetValue(authored, out int material)) {
                    materials.Add(aoOnly ? reader.ReadAoSurface(authored, true) : reader.ReadSurface(authored));
                    material = materials.Count - 1;
                    materialIds.Add(authored, material);
                }
                return material;
            }

            /// <summary>The snapshot of what was read; null when nothing was, or all of it at one point, and nothing is required.
            /// Plain data: safe on a worker.</summary>
            internal RemeshSource Join(CancellationToken token)
            {
                int vertices = 0, corners = 0;
                foreach (var part in parts) {
                    vertices += part.mesh.positions.Length;
                    foreach (var triangles in part.mesh.triangles) corners += triangles?.Length ?? 0;
                }
                if (corners == 0) {
                    if (!required) return null;
                    throw new InvalidOperationException("No source triangles found." + (leftOut.Count > 0 ? " " + LeftOutWords(leftOut, renderers.Count) : ""));
                }
                var source = new RemeshSource { positions = new Vector3[vertices], hasColors = parts.Exists(part => part.mesh.colors != null),
                    vertexRenderer = new int[vertices], indices = new int[corners], faceMaterials = new int[corners / 3], faceLightmaps = new int[corners / 3],
                    lightmapRefs = lightmapRefs.ToArray(), materials = materials.ToArray(),
                    groundNormal = worldToSpace.inverse.transpose.MultiplyVector(Vector3.up).normalized,
                    warnings = reader.warnings.ToArray(), TextureReadbacks = reads.Readbacks,
                    rendererToSpace = parts.ConvertAll(part => part.transform).ToArray(), rendererLayer = parts.ConvertAll(part => part.layer).ToArray() };
                if (!geometryOnly) {
                    source.normals = new Vector3[vertices]; source.tangents = new Vector4[vertices];
                    source.uv = new Vector2[vertices]; source.uv2 = new Vector2[vertices]; source.colors = new Color[vertices];
                }
                int firstVertex = 0, corner = 0;
                for (int id = 0; id < parts.Count; ++id) {
                    token.ThrowIfCancellationRequested();
                    PutVertices(parts[id], id, source, firstVertex);
                    corner = PutFaces(parts[id], source, firstVertex, corner);
                    firstVertex += parts[id].mesh.positions.Length;
                }
                var bounds = new Bounds(source.positions[0], Vector3.zero);
                foreach (var p in source.positions) bounds.Encapsulate(p);
                if (bounds.size.magnitude <= 1e-8f) {
                    if (!required) return null;
                    throw new InvalidOperationException("Every point of the original lies at one place: there is no surface to remesh.");
                }
                source.diagonal = bounds.size.magnitude;
                return source;
            }

            static void PutVertices(Part part, int id, RemeshSource source, int first)
            {
                var mesh = part.mesh; int count = mesh.positions.Length;
                for (int i = 0; i < count; ++i) {
                    source.vertexRenderer[first + i] = id;
                    source.positions[first + i] = part.transform.MultiplyPoint3x4(mesh.positions[i]);
                }
                if (source.normals == null) return;
                float sign = part.transform.determinant < 0 ? -1 : 1;
                for (int i = 0; i < count; ++i) {
                    int v = first + i;
                    Vector3 nn = part.normalTransform.MultiplyVector(mesh.normals[i]).normalized;
                    source.normals[v] = nn;
                    Vector4 t = mesh.tangents != null ? mesh.tangents[i] : new Vector4(1, 0, 0, 1);
                    Vector3 tt = part.transform.MultiplyVector(new Vector3(t.x, t.y, t.z));
                    tt = (tt - nn * Vector3.Dot(nn, tt)).normalized;
                    source.tangents[v] = new Vector4(tt.x, tt.y, tt.z, t.w * sign);
                }
                if (mesh.uv != null) Array.Copy(mesh.uv, 0, source.uv, first, count);
                if (mesh.uv2 != null) Array.Copy(mesh.uv2, 0, source.uv2, first, count);
                if (mesh.colors != null) Array.Copy(mesh.colors, 0, source.colors, first, count);
                else Array.Fill(source.colors, Color.white, first, count);
            }

            static int PutFaces(Part part, RemeshSource source, int firstVertex, int corner)
            {
                bool mirrored = part.transform.determinant < 0;
                for (int sub = 0; sub < part.mesh.triangles.Length; ++sub) {
                    var tri = part.mesh.triangles[sub];
                    if (tri == null) continue;
                    for (int i = 0; i < tri.Length; i += 3, corner += 3) {
                        source.indices[corner] = firstVertex + tri[i];
                        source.indices[corner + 1] = firstVertex + tri[i + (mirrored ? 2 : 1)];
                        source.indices[corner + 2] = firstVertex + tri[i + (mirrored ? 1 : 2)];
                        source.faceMaterials[corner / 3] = part.materials[sub];
                        source.faceLightmaps[corner / 3] = part.lightmap;
                    }
                }
                return corner;
            }
        }
    }
}
