// VisibilityRaster.cs — the views from the eyes rendered on the GPU, as occlusion-culling bakers do: each eye draws the six
// faces of a cube around it, every blocking triangle in the colour of the object it belongs to (VisibilityId.shader), and
// a compute kernel (VisibilityMark.compute) sets a bit for each object a view shows. The analysis uses those eyes first,
// then verifies all remaining eyes before calling an object hidden. Main thread only: the tab advances
// it a slice at a time from the editor's update while the worker waits for its answer (VisibilitySeen).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    /// <summary>What the rendered views showed: per object, some of the eyes that saw a pixel of it.</summary>
    internal sealed class VisibilitySeen
    {
        // Per target: up to EyesKept eyes (indices into the eyes) that showed it, spread over all of them, the nearest
        // included; null when no view showed it.
        public int[][] eyes;
        // The angle of one pixel of a view, radians: an object narrower than a few of them can fall between pixels.
        public float pixelAngle;
    }

    internal sealed class VisibilityRaster : IDisposable
    {
        // Eyes rendered per command buffer and read back together.
        const int Batch = 32;
        // Triangles of one drawn piece: the pieces outside a face's frustum or out of reach are not drawn.
        const int ChunkTriangles = 1 << 17;
        public const int EyesKept = 128;
        const float Near = .05f;

        // The six faces of the cube: forward and up.
        static readonly Vector3[] Forward = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
        static readonly Vector3[] Up = { Vector3.up, Vector3.up, Vector3.back, Vector3.forward, Vector3.up, Vector3.up };

        readonly Vector3[] eyes;
        readonly VisibilityScene scene;
        readonly VisibilityProgress progress;
        readonly int size, words, targetCount;
        readonly float far;
        readonly List<Mesh> meshes = new List<Mesh>();
        readonly List<Bounds> bounds = new List<Bounds>();
        // Per mesh: the properties it is drawn with, its mask's (VisibilityScene.clip) or the solid ones.
        readonly List<MaterialPropertyBlock> drawnWith = new List<MaterialPropertyBlock>();
        readonly List<Texture2D> maskTextures = new List<Texture2D>();
        Material material;
        ComputeShader compute;
        int markKernel, clearKernel;
        RenderTexture view;
        ComputeBuffer seen;
        CommandBuffer commands;
        uint[] rows;
        int next;

        // Per target: the eyes kept, how many eyes showed it in all (for the even spread), the nearest one and its distance.
        readonly List<int>[] kept;
        readonly int[] showed, nearest;
        readonly float[] nearestDistance;
        uint random = 0x9E3779B9u;

        public int Done => next;
        public int Total => eyes.Length;

        /// <summary>Null with the reason when the GPU cannot do it (no compute shaders, a shader missing or not compiled).</summary>
        public static VisibilityRaster TryCreate(VisibilityScene scene, Vector3[] eyes, VisibilitySettings settings, VisibilityProgress progress, out string why)
        {
            why = null;
            if (!SystemInfo.supportsComputeShaders) { why = "this GPU or graphics API has no compute shaders"; return null; }
            if (scene.targets.Count >= (1 << 24) - 1) { why = "more objects than a view can tell apart"; return null; }
            var shader = Shader.Find("Hidden/MeshLab/VisibilityId");
            if (shader == null || !shader.isSupported) { why = "VisibilityId.shader is missing or does not compile here"; return null; }
            var compute = ComputeShaders.Find("VisibilityMark");
            if (compute == null) { why = "VisibilityMark.compute is missing"; return null; }
            int mark = compute.FindKernel("Mark"), clear = compute.FindKernel("Clear");
            if (!compute.IsSupported(mark) || !compute.IsSupported(clear)) { why = "VisibilityMark.compute does not compile here"; return null; }
            var raster = new VisibilityRaster(scene, eyes, settings, progress);
            try
            {
                raster.Build(shader, compute, mark, clear);
                return raster;
            }
            catch (Exception ex)
            {
                raster.Dispose();
                why = ex.Message;
                return null;
            }
        }

        VisibilityRaster(VisibilityScene scene, Vector3[] eyes, VisibilitySettings settings, VisibilityProgress progress)
        {
            this.scene = scene;
            this.eyes = eyes;
            this.progress = progress;
            size = Mathf.Clamp(settings.renderSize, 32, 1024);
            targetCount = scene.targets.Count;
            words = Math.Max(1, (targetCount + 31) / 32);
            far = settings.maxDistance > 0f ? settings.maxDistance : SceneReach(scene);
            kept = new List<int>[targetCount];
            showed = new int[targetCount];
            nearest = new int[targetCount];
            nearestDistance = new float[targetCount];
            for (int t = 0; t < targetCount; t++) { nearest[t] = -1; nearestDistance[t] = float.MaxValue; }
        }

        static float SceneReach(VisibilityScene scene)
        {
            if (scene.vertices.Length == 0) return 1000f;
            var all = new Bounds(scene.vertices[0], Vector3.zero);
            foreach (var v in scene.vertices) all.Encapsulate(v);
            return Mathf.Max(10f, all.size.magnitude);
        }

        void Build(Shader shader, ComputeShader compute, int mark, int clear)
        {
            this.compute = compute;
            markKernel = mark;
            clearKernel = clear;
            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };

            // The number each vertex draws with: 1 + its object's index, 0 for a vertex of no judged object.
            var ids = new int[scene.vertices.Length];
            for (int t = 0; t < targetCount; t++)
            {
                var target = scene.targets[t];
                for (int v = target.vertexStart; v < target.vertexEnd; v++) ids[v] = t + 1;
            }
            int faces = scene.occluders.Length / 3;
            var order = new int[faces];
            var centres = new Vector3[faces];
            for (int f = 0; f < faces; f++)
            {
                order[f] = f;
                centres[f] = (scene.vertices[scene.occluders[f * 3]] + scene.vertices[scene.occluders[f * 3 + 1]] + scene.vertices[scene.occluders[f * 3 + 2]]) / 3f;
            }
            var map = new int[scene.vertices.Length];
            for (int i = 0; i < map.Length; i++) map[i] = -1;
            Pieces(order, centres, ids, map);

            view = new RenderTexture(size * 3, size * 2, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
            {
                hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, useMipMap = false, autoGenerateMips = false,
            };
            if (!view.Create()) throw new InvalidOperationException("the view texture could not be made");
            seen = new ComputeBuffer(Batch * words, 4);
            rows = new uint[Batch * words];
            commands = new CommandBuffer { name = "MeshLab Visibility" };
        }

        // The faces split into meshes, those of each mask apart (the solid ones first): a mesh is drawn with one mask.
        void Pieces(int[] order, Vector3[] centres, int[] ids, int[] map)
        {
            int faces = order.Length;
            var clip = scene.clip;
            if (clip == null)
            {
                Split(order, 0, faces, centres, ids, map, Solid());
                return;
            }
            var byMask = new int[faces];
            for (int f = 0; f < faces; f++) byMask[f] = f < clip.maskOf.Length ? clip.maskOf[f] : -1;
            Array.Sort((int[])byMask.Clone(), order);
            var textures = new Dictionary<int, Texture2D>();
            int start = 0;
            while (start < faces)
            {
                int mask = byMask[order[start]], end = start;
                while (end < faces && byMask[order[end]] == mask) end++;
                var with = mask < 0 ? Solid() : Masked(clip, mask, textures);
                Split(order, start, end - start, centres, ids, map, with);
                start = end;
            }
        }

        // The faces in [start, start + count) of order, split along the longest side of their centres until a piece is small
        // enough, each piece one mesh in world space.
        void Split(int[] order, int start, int count, Vector3[] centres, int[] ids, int[] map, MaterialPropertyBlock with)
        {
            if (count == 0) return;
            if (count > ChunkTriangles)
            {
                var box = new Bounds(centres[order[start]], Vector3.zero);
                for (int i = start + 1; i < start + count; i++) box.Encapsulate(centres[order[i]]);
                var extent = box.size;
                int axis = extent.x >= extent.y && extent.x >= extent.z ? 0 : extent.y >= extent.z ? 1 : 2;
                // A slice of its own: Array.Sort's range indexes both arrays alike.
                var keys = new float[count];
                var slice = new int[count];
                for (int i = 0; i < count; i++) { slice[i] = order[start + i]; keys[i] = centres[slice[i]][axis]; }
                Array.Sort(keys, slice);
                Array.Copy(slice, 0, order, start, count);
                int half = count / 2;
                Split(order, start, half, centres, ids, map, with);
                Split(order, start + half, count - half, centres, ids, map, with);
                return;
            }
            var positions = new List<Vector3>(count);
            var uvs = new List<Vector2>(count);
            var maskUvs = scene.clip != null ? new List<Vector2>(count) : null;
            var used = new List<int>(count);
            var indices = new int[count * 3];
            for (int i = 0; i < count; i++)
            {
                int f = order[start + i];
                for (int k = 0; k < 3; k++)
                {
                    int v = scene.occluders[f * 3 + k];
                    if (map[v] < 0)
                    {
                        map[v] = positions.Count;
                        positions.Add(scene.vertices[v]);
                        uvs.Add(new Vector2(ids[v], 0f));
                        maskUvs?.Add(v < scene.clip.uvs.Length ? scene.clip.uvs[v] : Vector2.zero);
                        used.Add(v);
                    }
                    indices[i * 3 + k] = map[v];
                }
            }
            foreach (int v in used) map[v] = -1;
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(positions);
            mesh.SetUVs(0, uvs);
            if (maskUvs != null) mesh.SetUVs(1, maskUvs);
            mesh.SetIndices(indices, MeshTopology.Triangles, 0, false);
            mesh.RecalculateBounds();
            bounds.Add(mesh.bounds);
            mesh.UploadMeshData(true);
            meshes.Add(mesh);
            drawnWith.Add(with);
        }

        // A solid mesh's properties: a white mask no texel of which is under the threshold.
        static MaterialPropertyBlock Solid()
        {
            var block = new MaterialPropertyBlock();
            block.SetTexture("_Mask", Texture2D.whiteTexture);
            block.SetVector("_MaskST", new Vector4(1f, 1f, 0f, 0f));
            block.SetFloat("_Threshold", 0f);
            return block;
        }

        static TextureWrapMode WrapMode(int wrap)
        {
            if (wrap == TriangleAlphaClip.Clamp) return TextureWrapMode.Clamp;
            if (wrap == TriangleAlphaClip.Mirror) return TextureWrapMode.Mirror;
            return wrap == TriangleAlphaClip.MirrorOnce ? TextureWrapMode.MirrorOnce : TextureWrapMode.Repeat;
        }

        // A cutout mask's properties: its texels as a single-channel texture (one per image, shared by the masks that read
        // it), sampled as the rays read it (nearest texel, wrapped or clamped), its tiling and its threshold.
        MaterialPropertyBlock Masked(TriangleAlphaClip clip, int mask, Dictionary<int, Texture2D> textures)
        {
            var m = clip.masks[mask];
            if (!textures.TryGetValue(m.start, out var texture))
            {
                texture = new Texture2D(m.width, m.height, TextureFormat.R8, false, true)
                {
                    hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point,
                    wrapModeU = WrapMode(m.wrapU),
                    wrapModeV = WrapMode(m.wrapV),
                };
                var pixels = new byte[m.width * m.height];
                Array.Copy(clip.texels, m.start, pixels, 0, pixels.Length);
                texture.SetPixelData(pixels, 0);
                texture.Apply(false, true);
                textures[m.start] = texture;
                maskTextures.Add(texture);
            }
            var block = new MaterialPropertyBlock();
            block.SetTexture("_Mask", texture);
            block.SetVector("_MaskST", m.scaleOffset);
            block.SetFloat("_Threshold", m.threshold);
            return block;
        }

        /// <summary>Renders batches of eyes for about the given time. True once every eye is done.</summary>
        public bool Step(double seconds)
        {
            var clock = Stopwatch.StartNew();
            while (next < eyes.Length && clock.Elapsed.TotalSeconds < seconds)
            {
                int count = Math.Min(Batch, eyes.Length - next);
                RenderBatch(next, count);
                next += count;
                progress.done = next;
            }
            return next >= eyes.Length;
        }

        void RenderBatch(int first, int count)
        {
            var cmd = commands;
            cmd.Clear();
            cmd.SetComputeIntParam(compute, "_Count", Batch * words);
            cmd.SetComputeBufferParam(compute, clearKernel, "_Seen", seen);
            cmd.DispatchCompute(compute, clearKernel, (Batch * words + 63) / 64, 1, 1);
            cmd.SetComputeTextureParam(compute, markKernel, "_Ids", view);
            cmd.SetComputeBufferParam(compute, markKernel, "_Seen", seen);
            cmd.SetComputeIntParam(compute, "_Width", size * 3);
            cmd.SetComputeIntParam(compute, "_Height", size * 2);
            cmd.SetComputeIntParam(compute, "_Words", words);
            var projection = Matrix4x4.Perspective(90f, 1f, Near, far);
            var gpuProjection = GL.GetGPUProjectionMatrix(projection, true);
            var planes = new Plane[6];
            float reach = far * 1.7320508f;
            for (int slot = 0; slot < count; slot++)
            {
                var eye = eyes[first + slot];
                cmd.SetRenderTarget(view);
                cmd.ClearRenderTarget(true, true, Color.clear);
                for (int face = 0; face < 6; face++)
                {
                    // Unity's camera convention: the view looks down its -Z.
                    var worldToView = Matrix4x4.Scale(new Vector3(1f, 1f, -1f))
                        * Matrix4x4.TRS(eye, Quaternion.LookRotation(Forward[face], Up[face]), Vector3.one).inverse;
                    GeometryUtility.CalculateFrustumPlanes(projection * worldToView, planes);
                    cmd.SetViewport(new Rect(face % 3 * size, face / 3 * size, size, size));
                    cmd.SetGlobalMatrix("_VisibilityVP", gpuProjection * worldToView);
                    for (int m = 0; m < meshes.Count; m++)
                    {
                        var box = bounds[m];
                        if (box.SqrDistance(eye) > reach * reach || !GeometryUtility.TestPlanesAABB(planes, box)) continue;
                        cmd.DrawMesh(meshes[m], Matrix4x4.identity, material, 0, 0, drawnWith[m]);
                    }
                }
                cmd.SetComputeIntParam(compute, "_Slot", slot);
                cmd.DispatchCompute(compute, markKernel, (size * 3 + 7) / 8, (size * 2 + 7) / 8, 1);
            }
            Graphics.ExecuteCommandBuffer(cmd);
            seen.GetData(rows, 0, 0, count * words);
            for (int slot = 0; slot < count; slot++)
            {
                int eye = first + slot;
                for (int w = 0; w < words; w++)
                {
                    uint bits = rows[slot * words + w];
                    while (bits != 0)
                    {
                        int bit = TrailingZeros(bits);
                        bits &= bits - 1;
                        int target = w * 32 + bit;
                        if (target < targetCount) Record(target, eye);
                    }
                }
            }
        }

        // Keeps an even sample of the eyes that showed the target (reservoir sampling, repeatable), and its nearest one.
        void Record(int target, int eye)
        {
            int n = ++showed[target];
            var list = kept[target] ?? (kept[target] = new List<int>(8));
            if (list.Count < EyesKept) list.Add(eye);
            else
            {
                random ^= random << 13;
                random ^= random >> 17;
                random ^= random << 5;
                long pick = random % (uint)n;
                if (pick < EyesKept) list[(int)pick] = eye;
            }
            float d = (eyes[eye] - scene.targets[target].bounds.center).sqrMagnitude;
            if (d < nearestDistance[target]) { nearestDistance[target] = d; nearest[target] = eye; }
        }

        static int TrailingZeros(uint value)
        {
            int n = 0;
            if ((value & 0xFFFF) == 0) { n += 16; value >>= 16; }
            if ((value & 0xFF) == 0) { n += 8; value >>= 8; }
            if ((value & 0xF) == 0) { n += 4; value >>= 4; }
            if ((value & 0x3) == 0) { n += 2; value >>= 2; }
            if ((value & 0x1) == 0) n += 1;
            return n;
        }

        public VisibilitySeen Result()
        {
            var result = new VisibilitySeen { eyes = new int[targetCount][], pixelAngle = Mathf.PI * .5f / size };
            for (int t = 0; t < targetCount; t++)
            {
                var list = kept[t];
                if (list == null) continue;
                if (nearest[t] >= 0 && !list.Contains(nearest[t])) list.Add(nearest[t]);
                result.eyes[t] = list.ToArray();
            }
            return result;
        }

        public void Dispose()
        {
            foreach (var mesh in meshes) if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
            meshes.Clear();
            drawnWith.Clear();
            foreach (var texture in maskTextures) if (texture != null) UnityEngine.Object.DestroyImmediate(texture);
            maskTextures.Clear();
            if (material != null) UnityEngine.Object.DestroyImmediate(material);
            material = null;
            if (view != null) { view.Release(); UnityEngine.Object.DestroyImmediate(view); }
            view = null;
            seen?.Release();
            seen = null;
            commands?.Release();
            commands = null;
        }
    }
}
