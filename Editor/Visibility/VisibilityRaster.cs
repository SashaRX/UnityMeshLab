// VisibilityRaster.cs — the views from the eyes rendered on the GPU, as occlusion-culling bakers do: each eye draws the six
// faces of a cube around it, every blocking triangle in the colour of the object it belongs to (VisibilityId.shader), and
// a compute kernel (VisibilityMark.compute) sets a bit for each object a view shows. The analysis uses those eyes first,
// then verifies all remaining eyes before calling an object hidden. Main thread only: the tab advances
// it a slice at a time from the editor's update while the worker waits for its answer (VisibilitySeen). The triangles come
// split into pieces by the worker (VisibilityPieces); here each piece becomes a mesh, one at a time. The eyes go to the
// graphics card in batches as large as fit the slice. Only timed batches and final editor teardown may wait for the card.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab
{
    /// <summary>What the rendered views showed: per object, some of the eyes that saw a pixel of it.</summary>
    internal sealed class VisibilitySeen
    {
        // Per target: up to EyesKept eyes (indices into the eyes) that showed it, spread over all of them, and the nearest
        // one beside them; null when no view showed it.
        public int[][] eyes;
        // The angle of one pixel of a view, radians: an object narrower than a few of them can fall between pixels.
        public float pixelAngle;
    }

    internal sealed class VisibilityRaster : IDisposable
    {
        // The most eyes rendered per command buffer and read back together.
        const int Batch = 32;
        // Batches on their way through the graphics card at once: the next ones are drawn while an answer travels back, and
        // the editor's own frame, drawn after them, waits for these few at most.
        const int Flights = 3;
        // A batch is timed anew this often: what an eye costs changes along the level.
        const double TimedAgainSeconds = 1.0;
        // The card gave no answer for this long: a request a lost device never answers.
        const double SilenceSeconds = 120.0;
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
        // What the meshes are still to be made of.
        readonly VisibilityPieces pieces;
        readonly List<Mesh> meshes = new List<Mesh>();
        readonly List<Bounds> bounds = new List<Bounds>();
        // Per mesh: the properties it is drawn with, its mask's (VisibilityScene.clip) or the solid ones.
        readonly List<MaterialPropertyBlock> drawnWith = new List<MaterialPropertyBlock>();
        // One per image, shared by the masks that read it, by its first texel.
        readonly Dictionary<int, Texture2D> maskTextures = new Dictionary<int, Texture2D>();
        // The mask of the mesh made last and its properties: a mask's pieces come one after another.
        int lastMask = -1;
        MaterialPropertyBlock lastBlock;
        Material material;
        ComputeShader compute;
        int markKernel, clearKernel;
        RenderTexture view;
        CommandBuffer commands;
        readonly Plane[] planes = new Plane[6];
        // The answers are taken on a later step; off: each batch is waited for.
        readonly bool behind;
        // The buffers, those free for the next batch, and the batches sent, in their order.
        readonly List<Rows> buffers = new List<Rows>(Flights);
        readonly Stack<Rows> free = new Stack<Rows>();
        readonly Queue<Flight> flying = new Queue<Flight>(Flights);
        // The first eye not sent yet, and how many are answered for.
        int next, answered;
        // The batch timed last, its eyes and its seconds (0 eyes: none yet), and the time since.
        int timedEyes;
        double timedSeconds;
        bool warm;
        readonly Stopwatch sinceTimed = new Stopwatch(), sinceStep = new Stopwatch();
        double silence;

        // Which objects each eye of a batch showed: a row of bits per eye, on the graphics card and as read back.
        internal sealed class Rows
        {
            internal readonly ComputeBuffer seen;
            internal readonly uint[] read;

            internal Rows(int size)
            {
                read = new uint[size];
                seen = new ComputeBuffer(size, 4);
            }
        }

        // A batch sent, until its answer is taken.
        internal sealed class Flight
        {
            AsyncGPUReadbackRequest request;
            int expected;
            bool there, dropped;
            // The batches given up whose answers are still on their way, of every run.
            internal static int Draining { get; private set; }

            internal Flight(Rows rows, int first, int count)
            {
                Rows = rows;
                First = first;
                Count = count;
            }

            internal Rows Rows { get; }
            internal int First { get; }
            internal int Count { get; }
            internal Exception Error { get; private set; }

            internal void Ask(int size)
            {
                expected = size;
                request = AsyncGPUReadback.Request(Rows.seen, size * 4, 0, Answer);
            }

            // Copied as soon as it is there: Unity lets go of a finished request's data a frame later.
            internal void Answer(AsyncGPUReadbackRequest done)
            {
                if (there) return;
                there = true;
                if (dropped)
                {
                    OnUpdate(CheckDropped, false);
                    AssemblyReloadEvents.beforeAssemblyReload -= FinishDropped;
                    EditorApplication.quitting -= FinishDropped;
                    Draining--;
                    Rows.seen.Release();
                    return;
                }
                // Unity can call this outside Step. Never let a failed copy pass off the previous batch as this one.
                try
                {
                    if (done.hasError) throw new InvalidOperationException("GPU readback failed");
                    var data = done.GetData<uint>();
                    if (data.Length != expected) throw new InvalidOperationException("incomplete GPU readback");
                    NativeArray<uint>.Copy(data, Rows.read, expected);
                }
                catch (Exception ex) { Error = ex; }
            }

            internal bool There()
            {
                if (there) return true;
                if (!request.done && !request.hasError) request.Update();
                if (!there && (request.done || request.hasError)) Answer(request);
                return there;
            }

            // No more Steps after cancellation. Keep just this batch alive until either callback or poll observes completion.
            internal void Drop(bool shuttingDown)
            {
                if (dropped) return;
                dropped = true;
                if (there) { Rows.seen.Release(); return; }
                Draining++;
                OnUpdate(CheckDropped, true);
                AssemblyReloadEvents.beforeAssemblyReload += FinishDropped;
                EditorApplication.quitting += FinishDropped;
                if (shuttingDown) FinishDropped();
            }

            // The editor's update is a static field, not an event.
            static void OnUpdate(EditorApplication.CallbackFunction check, bool asked)
            {
                if (asked) EditorApplication.update += check;
                else EditorApplication.update -= check;
            }

            void CheckDropped()
            {
                if (!there && (request.done || request.hasError)) Answer(request);
            }

            // The last chance before our managed callbacks disappear. Never wait on Cancel, timeout, or window close.
            void FinishDropped()
            {
                if (there) return;
                try
                {
                    if (!request.done && !request.hasError) request.WaitForCompletion();
                }
                catch (Exception ex)
                {
                    // Don't lose the other buffers on a device error, or assume the GPU has stopped using this one.
                    UvtLog.Warn("[Visibility] Could not finish GPU readback at shutdown: " + ex.Message);
                    CheckDropped();
                    return;
                }
                Answer(request);
            }
        }

        // Per target: the eyes kept, how many eyes showed it in all (for the even spread), the nearest one and its distance.
        readonly List<int>[] kept;
        readonly int[] showed, nearest;
        readonly float[] nearestDistance;
        uint random = 0x9E3779B9u;

        /// <summary>
        /// Why the views cannot be rendered here (no compute shaders, a shader missing or not compiled); null when they can.
        /// Asked before the triangles are split for them.
        /// </summary>
        public static string BlockedBy(VisibilityScene scene) => Find(scene, out _, out _, out _, out _);

        static string Find(VisibilityScene scene, out Shader shader, out ComputeShader compute, out int mark, out int clear)
        {
            shader = null;
            compute = null;
            mark = clear = 0;
            if (!SystemInfo.supportsComputeShaders) return "this GPU or graphics API has no compute shaders";
            if (scene.targets.Count >= (1 << 24) - 1) return "more objects than a view can tell apart";
            shader = Shader.Find("Hidden/MeshLab/VisibilityId");
            if (shader == null || !shader.isSupported) return "VisibilityId.shader is missing or does not compile here";
            compute = ComputeShaders.Find("VisibilityMark");
            if (compute == null) return "VisibilityMark.compute is missing";
            if (compute.HasKernel("Mark") && compute.HasKernel("Clear"))
            {
                mark = compute.FindKernel("Mark");
                clear = compute.FindKernel("Clear");
                if (compute.IsSupported(mark) && compute.IsSupported(clear)) return null;
            }
            return "VisibilityMark.compute does not compile here";
        }

        /// <summary>
        /// Null with the reason when the GPU cannot do it (BlockedBy, a texture that cannot be made). pieces: the scene's
        /// triangles split on a worker (VisibilityPieces.Of); null: split here, in this call. behind: the answers are taken on
        /// a later step, for a caller that gives the editor its frames between them; one that steps in a loop waits for each.
        /// </summary>
        public static VisibilityRaster TryCreate(VisibilityScene scene, Vector3[] eyes, VisibilitySettings settings, VisibilityProgress progress,
            VisibilityPieces pieces, bool behind, out string why)
        {
            why = Find(scene, out var shader, out var compute, out int mark, out int clear);
            if (why != null) return null;
            if (behind && Flight.Draining >= Flights)
            {
                why = "the previous GPU readbacks are still pending";
                return null;
            }
            VisibilityRaster raster = null;
            try
            {
                raster = new VisibilityRaster(scene, eyes, settings, progress, pieces ?? VisibilityPieces.Of(scene, settings.maxDistance),
                    behind && SystemInfo.supportsAsyncGPUReadback);
                raster.Build(shader, compute, mark, clear);
                AssemblyReloadEvents.beforeAssemblyReload += raster.Shutdown;
                EditorApplication.quitting += raster.Shutdown;
                return raster;
            }
            catch (Exception ex)
            {
                raster?.Dispose();
                why = ex.Message;
                return null;
            }
        }

        public static VisibilityRaster TryCreate(VisibilityScene scene, Vector3[] eyes, VisibilitySettings settings, VisibilityProgress progress, out string why) =>
            TryCreate(scene, eyes, settings, progress, null, false, out why);

        VisibilityRaster(VisibilityScene scene, Vector3[] eyes, VisibilitySettings settings, VisibilityProgress progress, VisibilityPieces pieces, bool behind)
        {
            this.scene = scene;
            this.eyes = eyes;
            this.progress = progress;
            this.pieces = pieces;
            this.behind = behind;
            size = Mathf.Clamp(settings.renderSize, 32, 1024);
            targetCount = scene.targets.Count;
            words = Math.Max(1, (targetCount + 31) / 32);
            far = pieces.Reach;
            kept = new List<int>[targetCount];
            showed = new int[targetCount];
            nearest = new int[targetCount];
            nearestDistance = new float[targetCount];
            for (int t = 0; t < targetCount; t++) { nearest[t] = -1; nearestDistance[t] = float.MaxValue; }
        }

        void Build(Shader shader, ComputeShader compute, int mark, int clear)
        {
            this.compute = compute;
            markKernel = mark;
            clearKernel = clear;
            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };

            view = new RenderTexture(size * 3, size * 2, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
            {
                hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, useMipMap = false, autoGenerateMips = false,
            };
            if (!view.Create()) throw new InvalidOperationException("the view texture could not be made");
            int capacity = behind ? Flights - Flight.Draining : 1;
            for (int i = 0; i < capacity; i++) buffers.Add(new Rows(Batch * words));
            foreach (var rows in buffers) free.Push(rows);
            commands = new CommandBuffer { name = "MeshLab Visibility" };
        }

        // The next piece as a mesh in world space, its arrays let go.
        void MakeMesh()
        {
            var piece = pieces.Take();
            if (lastBlock == null || piece.Mask != lastMask) lastBlock = piece.Mask < 0 ? Solid() : Masked(scene.clip, piece.Mask);
            lastMask = piece.Mask;
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
            meshes.Add(mesh);
            mesh.SetVertices(piece.Positions);
            mesh.SetUVs(0, piece.Numbers);
            if (piece.MaskUvs != null) mesh.SetUVs(1, piece.MaskUvs);
            mesh.SetIndices(piece.Indices, MeshTopology.Triangles, 0, false);
            mesh.RecalculateBounds();
            bounds.Add(mesh.bounds);
            drawnWith.Add(lastBlock);
            mesh.UploadMeshData(true);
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

        // A cutout mask's properties: its texels as a single-channel texture, sampled as the rays read it (nearest texel,
        // wrapped or clamped), its tiling and its threshold.
        MaterialPropertyBlock Masked(TriangleAlphaClip clip, int mask)
        {
            var m = clip.masks[mask];
            if (!maskTextures.TryGetValue(m.start, out var texture))
            {
                texture = new Texture2D(m.width, m.height, TextureFormat.R8, false, true)
                {
                    hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point,
                    wrapModeU = WrapMode(m.wrapU),
                    wrapModeV = WrapMode(m.wrapV),
                };
                maskTextures[m.start] = texture;
                var pixels = new byte[m.width * m.height];
                Array.Copy(clip.texels, m.start, pixels, 0, pixels.Length);
                texture.SetPixelData(pixels, 0);
                texture.Apply(false, true);
            }
            var block = new MaterialPropertyBlock();
            block.SetTexture("_Mask", texture);
            block.SetVector("_MaskST", m.scaleOffset);
            block.SetFloat("_Threshold", m.threshold);
            return block;
        }

        /// <summary>
        /// Makes the meshes, then renders batches of eyes, for about the given time: a batch is as many eyes as take the
        /// graphics card that long. True once every eye is answered for.
        /// </summary>
        public bool Step(double seconds)
        {
            var clock = Stopwatch.StartNew();
            if (pieces.Count > 0)
            {
                do MakeMesh();
                while (pieces.Count > 0 && clock.Elapsed.TotalSeconds < seconds);
                return false;
            }
            TakeAnswers();
            double last = 0;
            while (next < eyes.Length && free.Count > 0 && clock.Elapsed.TotalSeconds + last < seconds)
            {
                double from = clock.Elapsed.TotalSeconds;
                if (!Send(seconds)) break;
                last = clock.Elapsed.TotalSeconds - from;
            }
            progress.done = answered;
            return answered >= eyes.Length;
        }

        // Sends the next batch; false while one is to be timed and others are still on their way.
        bool Send(double seconds)
        {
            int fit = Fit(timedEyes, timedSeconds, seconds);
            // Timed again at once while the batches grow: a small one is mostly what a batch costs whatever its size.
            bool timed = !behind || !warm || sinceTimed.Elapsed.TotalSeconds > TimedAgainSeconds || timedEyes < Batch && fit >= timedEyes * 2;
            if (timed && flying.Count > 0) return false;
            var flight = new Flight(free.Pop(), next, Math.Min(fit, eyes.Length - next));
            next += flight.Count;
            int asked = flight.Count * words;
            var clock = Stopwatch.StartNew();
            Render(flight.Rows.seen, flight.First, flight.Count);
            if (!timed)
            {
                flight.Ask(asked);
                flying.Enqueue(flight);
                return true;
            }
            flight.Rows.seen.GetData(flight.Rows.read, 0, 0, asked);
            // The first batch also waits for the meshes to reach the graphics card: its time says nothing of the next.
            if (warm)
            {
                timedEyes = flight.Count;
                timedSeconds = clock.Elapsed.TotalSeconds;
                sinceTimed.Restart();
            }
            warm = true;
            Take(flight);
            return true;
        }

        /// <summary>
        /// How many eyes take about the given time when the batch timed last took that long: at most four times as many, as
        /// a small batch says little of a large one. One while none was timed.
        /// </summary>
        internal static int Fit(int timedEyes, double timedSeconds, double seconds)
        {
            if (timedEyes <= 0) return 1;
            double most = Math.Min(Batch, timedEyes * 4.0);
            return (int)Math.Max(1.0, Math.Min(most, timedEyes * seconds / Math.Max(timedSeconds, 1e-6)));
        }

        // Takes the answers that are there, in the order of the eyes: the sample kept for an object depends on it (Record).
        void TakeAnswers()
        {
            // The editor may have stood still (a dialog, the machine asleep): that silence is not the graphics card's.
            double since = Math.Min(1.0, sinceStep.Elapsed.TotalSeconds);
            sinceStep.Restart();
            silence = flying.Count > 0 ? silence + since : 0;
            while (flying.Count > 0 && flying.Peek().There())
            {
                silence = 0;
                var flight = flying.Dequeue();
                if (flight.Error != null) throw new InvalidOperationException("the graphics card did not give the views back", flight.Error);
                Take(flight);
            }
            if (silence >= SilenceSeconds) throw new TimeoutException("the graphics card gave no answer");
        }

        void Take(Flight flight)
        {
            for (int slot = 0; slot < flight.Count; slot++)
                for (int w = 0; w < words; w++)
                {
                    uint bits = flight.Rows.read[slot * words + w];
                    while (bits != 0)
                    {
                        int bit = TrailingZeros(bits);
                        bits &= bits - 1;
                        int target = w * 32 + bit;
                        if (target < targetCount) Record(target, flight.First + slot);
                    }
                }
            answered += flight.Count;
            free.Push(flight.Rows);
        }

        // Draws the eyes' views and marks what they show in seen, a row per eye.
        void Render(ComputeBuffer seen, int first, int count)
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

        public void Dispose() => Release(false);

        void Shutdown() => Release(true);

        void Release(bool shuttingDown)
        {
            AssemblyReloadEvents.beforeAssemblyReload -= Shutdown;
            EditorApplication.quitting -= Shutdown;
            foreach (var flight in flying)
            {
                buffers.Remove(flight.Rows);
                flight.Drop(shuttingDown);
            }
            flying.Clear();
            free.Clear();
            foreach (var rows in buffers) rows.seen.Release();
            buffers.Clear();
            foreach (var mesh in meshes) if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
            meshes.Clear();
            drawnWith.Clear();
            foreach (var texture in maskTextures.Values) if (texture != null) UnityEngine.Object.DestroyImmediate(texture);
            maskTextures.Clear();
            if (material != null) UnityEngine.Object.DestroyImmediate(material);
            material = null;
            if (view != null) { view.Release(); UnityEngine.Object.DestroyImmediate(view); }
            view = null;
            commands?.Release();
            commands = null;
        }
    }
}
