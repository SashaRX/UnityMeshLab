using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor;

namespace SashaRX.MeshLab
{
    public static partial class VertexAOBaker
    {
        // ── GPU Path (Async Compute Ray Tracing) ──

        /// <summary>
        /// Start a non-blocking GPU AO bake. Returns a GpuAOBakeJob that drives itself
        /// via EditorApplication.update. Returns null if the compute shader is missing.
        /// </summary>
        internal static GpuAOBakeJob StartGPUBake(
            List<(Mesh mesh, Matrix4x4 transform)> meshes,
            VertexAOSettings settings,
            Action<Dictionary<Mesh, float[]>> onComplete,
            Action<string> onError)
            => StartGPUBake(meshes, null, settings, onComplete, onError);

        internal static GpuAOBakeJob StartGPUBake(
            List<(Mesh mesh, Matrix4x4 transform)> targets,
            List<(Mesh mesh, Matrix4x4 transform)> occluders,
            VertexAOSettings settings,
            Action<Dictionary<Mesh, float[]>> onComplete,
            Action<string> onError)
        {
            var computeShader = FindComputeShader("VertexAORayTrace");
            if (computeShader == null)
            {
                onError?.Invoke("Cannot find VertexAORayTrace compute shader.");
                return null;
            }

            GpuAOBakeJob job;
            try
            {
                job = new GpuAOBakeJob(computeShader, targets, occluders, settings, onComplete, onError);
            }
            catch (Exception ex)
            {
                UvtLog.Error($"[Vertex AO] GPU bake setup failed: {ex.Message}");
                onError?.Invoke(ex.Message);
                return null;
            }
            job.Start();
            return job;
        }

        /// <summary>
        /// Non-blocking GPU AO bake driven by EditorApplication.update: the kernels compiled one a tick, the meshes read
        /// a few ms a tick, the tree over them built on a worker, the buffers filled a mesh a tick, the directions traced in
        /// batches to avoid TDR, the answers read back through AsyncGPUReadback, and the face-area correction
        /// (<see cref="Corrected"/>) on a worker.
        /// </summary>
        internal class GpuAOBakeJob
        {
            enum Phase { Compiling, Reading, Building, Uploading, Dispatching, ReadingBack, Correcting, Cancelling, Done, Cancelled }

            Phase phase = Phase.Done;
            // Held from Start to Cleanup: the job lives on EditorApplication.update, which a script
            // reload wipes, and Cleanup with it. The GPU buffers would then stay until the editor quits.
            bool reloadLocked;
            readonly ComputeShader cs;
            readonly VertexAOSettings settings;
            readonly Action<Dictionary<Mesh, float[]>> onComplete;
            readonly Action<string> onError;

            // Kernels
            readonly int bakeKernel, finalKernel;

            // The meshes as arrays, read a step at a time
            readonly BakeGeometry geometry = new BakeGeometry();
            IEnumerator<float> reading;

            // The worker of Building and Correcting, and the cancel that stops it. It touches the geometry and
            // its own answers alone: the main thread takes them once it is over.
            Task worker;
            readonly CancellationTokenSource stop = new CancellationTokenSource();
            TriangleBvh tree;
            Vector3[] faceNormals;
            Vector3[] directions;
            Dictionary<Mesh, float[]> traced;
            readonly Dictionary<BakeGeometry.Target, float[]> corrected = new Dictionary<BakeGeometry.Target, float[]>();

            // Shared GPU buffers: the tree through GpuBvh, the directions here
            GpuBvh gpuBvh;
            ComputeBuffer dirBuf;

            // Per-mesh data
            struct MeshSlot
            {
                public BakeGeometry.Target target;
                public ComputeBuffer posBuf, normBuf, counterBuf, resultBuf;
                public int vertCount;
            }
            MeshSlot[] slots;

            // Readback requests (one per mesh), what each has answered so far, and how many have not yet
            AsyncGPUReadbackRequest[] readbackRequests;
            float[][] answers;
            int unanswered;
            AsyncGPUReadbackRequest cancellationBarrier;
            bool hasCancellationBarrier;

            // AsyncGPUReadback has no completion guarantee (device loss can
            // strand a request); polling phases time out instead of pinning
            // the job — and its buffers — forever.
            const double kReadbackTimeoutSec = 120.0;
            double stallStart;

            // Direction batching
            int dirCount;
            int dirBatchSize;
            int totalBatches;  // per mesh

            /// <summary>
            /// How many vertices one tick traces a batch of directions for. Small meshes go together up to here, since the
            /// next tick is a long wait beside their rays; a larger mesh goes alone. The dispatches of one tick reach the
            /// driver together, so their sum stays near one of a large mesh, for the driver's time limit and for a cancel.
            /// </summary>
            internal int VerticesPerTick { get; set; } = 65536;

            // The vertices of one thread group, [numthreads] of both kernels.
            const int GroupVertices = 64;

            /// <summary>The thread groups one dispatch may have; a mesh with more vertices goes in several.</summary>
            internal int GroupsPerDispatch { get; set; } = 65535;

            // Progress tracking
            int curMesh;
            int curBatch;
            int totalDispatches;
            int completedDispatches;

            /// <summary>
            /// The answers with the face-area correction, by mesh: what ApplyFaceAreaCorrection makes of the traced ones.
            /// There when onComplete is called.
            /// </summary>
            internal Dictionary<Mesh, float[]> Corrected { get; private set; }

            /// <summary>Bake progress 0..1 for UI display.</summary>
            public float Progress =>
                totalDispatches > 0 ? (float)completedDispatches / totalDispatches : 0f;

            /// <summary>True while the job is actively running.</summary>
            public bool IsRunning => phase != Phase.Done && phase != Phase.Cancelled;

            public string StatusText
            {
                get
                {
                    switch (phase)
                    {
                        case Phase.Compiling:
                            return "Compiling the shaders...";
                        case Phase.Reading:
                            return "Reading meshes...";
                        case Phase.Building:
                            return "Preparing the rays...";
                        case Phase.Uploading:
                            return "Handing the meshes to the GPU...";
                        case Phase.Dispatching:
                            return $"Baking mesh {curMesh + 1}/{slots.Length}, " +
                                   $"batch {curBatch + 1}/{totalBatches}";
                        case Phase.ReadingBack:
                            return "Reading back results...";
                        case Phase.Correcting:
                            return "Correcting large faces...";
                        case Phase.Cancelling:
                            return "Cancelling...";
                        default:
                            return "";
                    }
                }
            }

            public GpuAOBakeJob(
                ComputeShader computeShader,
                List<(Mesh mesh, Matrix4x4 transform)> targets,
                List<(Mesh mesh, Matrix4x4 transform)> occluders,
                VertexAOSettings settings,
                Action<Dictionary<Mesh, float[]>> onComplete,
                Action<string> onError)
            {
                this.cs = computeShader;
                this.settings = settings;
                this.onComplete = onComplete;
                this.onError = onError;

                // Filter out zero-vertex meshes — ComputeBuffer construction
                // rejects count==0, so one empty target would poison the batch.
                targets = targets?.FindAll(t => t.mesh != null && t.mesh.vertexCount > 0);
                occluders = occluders?.FindAll(t => t.mesh != null && t.mesh.vertexCount > 0);
                if (targets == null || targets.Count == 0)
                    throw new InvalidOperationException("GPU bake requires at least one target mesh.");

                if (!cs.HasKernel("BakeAO") || !cs.HasKernel("FinalizeAO"))
                    throw new InvalidOperationException("Vertex AO kernels are missing or unsupported.");
                bakeKernel = cs.FindKernel("BakeAO");
                finalKernel = cs.FindKernel("FinalizeAO");

                reading = geometry.Reading(targets, occluders);
            }

            // ── The kernels, one a tick ──

            bool bakeKernelReady;

            // Kernel indices alone do not prove support on the active API. Reject this backend before reading geometry; the
            // tool can then fall back to CPU on devices with tighter GPU limits. The first time in a session Unity compiles
            // the kernel to answer, in one call that cannot be split.
            void TickCompiling()
            {
                if (!cs.IsSupported(bakeKernelReady ? finalKernel : bakeKernel))
                    throw new InvalidOperationException("Vertex AO kernels are unsupported or failed to compile.");
                if (bakeKernelReady) phase = Phase.Reading;
                bakeKernelReady = true;
            }

            // ── Reading, on the main thread, a few ms a tick ──

            void TickReading()
            {
                double until = EditorApplication.timeSinceStartup + UiJob.SliceSeconds;
                while (reading.MoveNext())
                    if (EditorApplication.timeSinceStartup >= until) return;
                reading = null;
                if (geometry.Targets.Count == 0)
                    throw new InvalidOperationException("The meshes to bake are gone.");
                phase = Phase.Building;
                worker = Task.Run(BuildTree, stop.Token);
            }

            // ── The tree, on a worker ──

            void BuildTree()
            {
                if (!geometry.Assemble(() => stop.IsCancellationRequested)) stop.Token.ThrowIfCancellationRequested();
                if (geometry.Empty)
                    throw new InvalidOperationException("GPU bake did not receive any readable geometry.");
                tree = new TriangleBvh(geometry.AllVerts, geometry.AllTris, stop.Token);
                // Asked here, so that the upload does not walk the tree for it.
                _ = tree.Depth;
                stop.Token.ThrowIfCancellationRequested();
                faceNormals = MeshGeometry.FaceNormals(geometry.AllVerts, geometry.AllTris);
                directions = MeshGeometry.SphereDirections(settings.sampleCount);
            }

            void TickBuilding()
            {
                if (!WorkerDone()) return;
                slots = new MeshSlot[geometry.Targets.Count];
                uploaded = -1;
                phase = Phase.Uploading;
            }

            // Whether the worker is over; what it threw is thrown here.
            bool WorkerDone()
            {
                if (!worker.IsCompleted) return false;
                var over = worker;
                worker = null;
                if (over.IsFaulted) ExceptionDispatchInfo.Capture(over.Exception.InnerException).Throw();
                return true;
            }

            // ── The buffers, on the main thread, the tree in one tick and then a mesh or a few each ──

            // The meshes handed to the GPU so far; -1: not even the tree.
            int uploaded;

            void TickUploading()
            {
                if (uploaded < 0)
                {
                    UploadTree();
                    uploaded = 0;
                    return;
                }
                double until = EditorApplication.timeSinceStartup + UiJob.SliceSeconds;
                while (uploaded < slots.Length)
                {
                    UploadTarget(ref slots[uploaded], geometry.Targets[uploaded]);
                    uploaded++;
                    if (EditorApplication.timeSinceStartup >= until) break;
                }
                if (uploaded < slots.Length) return;
                phase = Phase.Dispatching;
            }

            void UploadTree()
            {
                // Upload the tree once (GpuBvh owns the buffers) and the directions
                gpuBvh = GpuBvh.TryCreateForBinding(tree, faceNormals);
                if (gpuBvh == null) throw new InvalidOperationException("GPU BVH unavailable (compute shaders unsupported, or no room for the tree).");
                dirBuf = new ComputeBuffer(directions.Length, 12);
                dirBuf.SetData(directions);
                // Only the GPU asks them from here on.
                tree = null;
                faceNormals = null;

                // Auto batch size: larger BVH → smaller batches to avoid TDR
                dirCount = directions.Length;
                int totalTris = geometry.AllTris.Length / 3;
                dirBatchSize = Mathf.Clamp(500000 / Mathf.Max(totalTris, 1), 8, 64);
                totalBatches = Mathf.CeilToInt((float)dirCount / dirBatchSize);
                totalDispatches = slots.Length * totalBatches;
            }

            static void UploadTarget(ref MeshSlot slot, BakeGeometry.Target target)
            {
                int count = target.worldPos.Length;
                slot.target = target;
                slot.vertCount = count;
                slot.posBuf = new ComputeBuffer(count, 12);
                slot.posBuf.SetData(target.worldPos);
                slot.normBuf = new ComputeBuffer(count, 12);
                slot.normBuf.SetData(target.worldNorm);
                slot.counterBuf = new ComputeBuffer(count, 8);
                slot.counterBuf.SetData(new uint[count * 2]);
                // The GPU has them; the correction works from the mesh's own arrays.
                target.worldPos = target.worldNorm = target.norms = null;
            }

            // The state all dispatches share, set before each: another user of the shader may have set its own since.
            void BindShared()
            {
                bool isThickness = settings.bakeType == AOBakeType.Thickness;
                gpuBvh.Bind(cs, bakeKernel);
                cs.SetBuffer(bakeKernel, "_Directions", dirBuf);
                cs.SetFloat("_MaxDist", settings.maxRadius > 0 ? settings.maxRadius : float.MaxValue);
                cs.SetFloat("_CosineWeighted", settings.cosineWeighted ? 1f : 0f);
                cs.SetFloat("_BinaryHit", settings.binaryHit ? 1f : 0f);
                cs.SetFloat("_FlipNormals", isThickness ? 1f : 0f);
                cs.SetFloat("_BackfaceCulling", settings.backfaceCulling ? 1f : 0f);
                cs.SetFloat("_GroundPlane", (settings.groundPlane && !isThickness) ? 1f : 0f);
                cs.SetFloat("_GroundY", settings.GroundY(geometry.Bounds));
            }

            public void Start()
            {
                phase = Phase.Compiling;
                curMesh = 0;
                curBatch = 0;
                completedDispatches = 0;
                EditorApplication.update += Tick;
                if (!reloadLocked) { EditorApplication.LockReloadAssemblies(); reloadLocked = true; }
            }

            public void Cancel()
            {
                if (!IsRunning) return;

                if (phase == Phase.Cancelling)
                    return;

                // Nothing is in flight yet, and the caller may destroy the meshes it gave right after this call.
                if (phase == Phase.Compiling || phase == Phase.Reading || phase == Phase.Uploading)
                {
                    phase = Phase.Cancelled;
                    Cleanup();
                    return;
                }
                stop.Cancel();

                // Do not release buffers while previously queued dispatches or readbacks
                // may still reference them. A readback queued after the dispatches acts as
                // a completion barrier; existing final readbacks provide the same guarantee.
                if (phase == Phase.Dispatching && completedDispatches > 0)
                {
                    int barrierMesh = Mathf.Clamp(curMesh, 0, slots.Length - 1);
                    cancellationBarrier = AsyncGPUReadback.Request(slots[barrierMesh].counterBuf);
                    hasCancellationBarrier = true;
                }

                phase = Phase.Cancelling;
                stallStart = EditorApplication.timeSinceStartup;
            }

            void Tick()
            {
                using (UiHoldMeter.Measure("Vertex AO on the GPU, " + phase)) TickPhase();
            }

            void TickPhase()
            {
                try
                {
                    switch (phase)
                    {
                        case Phase.Compiling:
                            TickCompiling();
                            break;
                        case Phase.Reading:
                            TickReading();
                            break;
                        case Phase.Building:
                            TickBuilding();
                            break;
                        case Phase.Uploading:
                            TickUploading();
                            break;
                        case Phase.Correcting:
                            TickCorrecting();
                            break;
                        case Phase.Dispatching:
                            TickDispatching();
                            break;
                        case Phase.ReadingBack:
                            TickReadback();
                            break;
                        case Phase.Cancelling:
                            TickCancelling();
                            break;
                        default:
                            EditorApplication.update -= Tick;
                            break;
                    }
                }
                catch (Exception ex)
                {
                    UvtLog.Error($"[Vertex AO] GPU bake error: {ex.Message}");
                    bool cancelled = phase == Phase.Cancelling;
                    phase = cancelled ? Phase.Cancelled : Phase.Done;
                    Cleanup();
                    if (!cancelled) onError?.Invoke(ex.Message);
                }
            }

            void TickDispatching()
            {
                double until = EditorApplication.timeSinceStartup + UiJob.SliceSeconds;
                int sent = 0, bound = -1;
                BindShared();
                do
                {
                    if (bound != curMesh) BindTarget(slots[curMesh]);
                    bound = curMesh;
                    sent += slots[curMesh].vertCount;
                    DispatchBatch();
                }
                while (phase == Phase.Dispatching && sent + slots[curMesh].vertCount <= VerticesPerTick
                       && EditorApplication.timeSinceStartup < until);
            }

            void BindTarget(in MeshSlot slot)
            {
                float extent = geometry.RayExtent(slot.target, settings);
                cs.SetFloat("_NormalOffset", 0.001f * extent);
                cs.SetFloat("_MinHitDist", 0.003f * extent);
                cs.SetInt("_VertexCount", slot.vertCount);
                cs.SetBuffer(bakeKernel, "_Positions", slot.posBuf);
                cs.SetBuffer(bakeKernel, "_Normals", slot.normBuf);
                cs.SetBuffer(bakeKernel, "_AOCounters", slot.counterBuf);
            }

            // The next batch of directions of the mesh at hand, and on to the next mesh after its last.
            void DispatchBatch()
            {
                int dirStart = curBatch * dirBatchSize;
                cs.SetInt("_DirStart", dirStart);
                cs.SetInt("_DirEnd", Mathf.Min(dirStart + dirBatchSize, dirCount));
                DispatchVertices(bakeKernel, slots[curMesh].vertCount);

                completedDispatches++;
                curBatch++;

                if (curBatch >= totalBatches)
                {
                    curBatch = 0;
                    curMesh++;
                    if (curMesh >= slots.Length)
                        BeginFinalize();
                }
            }

            // A dispatch with too many thread groups is refused with a line in the Console and no exception.
            void DispatchVertices(int kernel, int vertCount)
            {
                int most = GroupsPerDispatch * GroupVertices;
                for (int start = 0; start < vertCount; start += most)
                {
                    cs.SetInt("_VertexStart", start);
                    cs.Dispatch(kernel, (Mathf.Min(most, vertCount - start) + GroupVertices - 1) / GroupVertices, 1, 1);
                }
            }

            void BeginFinalize()
            {
                bool isThickness = settings.bakeType == AOBakeType.Thickness;
                stallStart = EditorApplication.timeSinceStartup;
                phase = Phase.ReadingBack;

                // Dispatch FinalizeAO for all meshes and issue async readback
                readbackRequests = new AsyncGPUReadbackRequest[slots.Length];
                answers = new float[slots.Length][];
                unanswered = slots.Length;
                for (int i = 0; i < slots.Length; i++)
                {
                    ref var slot = ref slots[i];
                    slot.resultBuf = new ComputeBuffer(slot.vertCount, 4);

                    cs.SetInt("_VertexCount", slot.vertCount);
                    cs.SetFloat("_Intensity", settings.intensity);
                    cs.SetFloat("_FlipNormals", isThickness ? 1f : 0f);
                    cs.SetBuffer(finalKernel, "_AOCounters", slot.counterBuf);
                    cs.SetBuffer(finalKernel, "_AOResult", slot.resultBuf);
                    DispatchVertices(finalKernel, slot.vertCount);

                    int mesh = i;
                    readbackRequests[i] = AsyncGPUReadback.Request(slot.resultBuf, request => TakeAnswer(mesh, request));
                }
            }

            // Unity keeps what a readback brought for one frame, and those of one bake may end frames apart: each is copied
            // as it comes. One that failed is asked once more, the traced answers still being in its buffer; failed again,
            // it leaves its place empty.
            void TakeAnswer(int mesh, AsyncGPUReadbackRequest request, bool again = false)
            {
                // After a cancel or a stall nobody waits for it.
                if (phase != Phase.ReadingBack) return;
                if (request.hasError && !again)
                {
                    readbackRequests[mesh] = AsyncGPUReadback.Request(slots[mesh].resultBuf, second => TakeAnswer(mesh, second, true));
                    return;
                }
                unanswered--;
                if (!request.hasError) answers[mesh] = request.GetData<float>().ToArray();
            }

            void TickReadback()
            {
                if (unanswered > 0)
                {
                    if (EditorApplication.timeSinceStartup - stallStart > kReadbackTimeoutSec)
                        FailStalled("result readback");
                    return;
                }

                var byTarget = new Dictionary<BakeGeometry.Target, float[]>();
                for (int i = 0; i < slots.Length; i++)
                    if (answers[i] != null) byTarget[slots[i].target] = answers[i];
                bool complete = byTarget.Count == slots.Length;
                readbackRequests = null;
                answers = null;
                ReleaseBuffers();

                if (!complete)
                {
                    phase = Phase.Done;
                    Cleanup();
                    onError?.Invoke("AsyncGPUReadback failed.");
                    return;
                }
                traced = geometry.ByMesh(byTarget);
                phase = Phase.Correcting;
                worker = Task.Run(() => CorrectFaces(byTarget), stop.Token);
            }

            // On a worker, which frees the tree it builds: the meshlab-rays plugin when it loads, else TriangleBvh. The
            // rays of the bake went through the GPU's tree, so this one is built only for a bake that has a face to correct.
            void CorrectFaces(Dictionary<BakeGeometry.Target, float[]> byTarget)
            {
                using var rays = geometry.AnyFaceToCorrect(byTarget, settings)
                    ? TriangleRays.Build(geometry.AllVerts, geometry.AllTris, stop.Token) : null;
                geometry.Correct(byTarget, corrected, rays, directions, settings, () => stop.IsCancellationRequested);
            }

            void TickCorrecting()
            {
                if (!WorkerDone()) return;
                Corrected = geometry.ByMesh(corrected);
                phase = Phase.Done;
                Cleanup();
                onComplete?.Invoke(traced);
            }

            void TickCancelling()
            {
                // The worker reads the arrays and may hold a native tree: it ends first, at the next node of the tree it
                // builds or the next face it corrects. What it threw meanwhile says nothing to anybody.
                if (worker != null && !worker.IsCompleted) return;
                _ = worker?.Exception;

                if (hasCancellationBarrier && !cancellationBarrier.done)
                {
                    if (EditorApplication.timeSinceStartup - stallStart > kReadbackTimeoutSec)
                        FailStalled("cancellation barrier readback");
                    return;
                }

                if (readbackRequests != null)
                {
                    for (int i = 0; i < readbackRequests.Length; i++)
                    {
                        if (!readbackRequests[i].done)
                        {
                            if (EditorApplication.timeSinceStartup - stallStart > kReadbackTimeoutSec)
                                FailStalled("final readback during cancel");
                            return;
                        }
                    }
                }

                phase = Phase.Cancelled;
                Cleanup();
            }

            void FailStalled(string what)
            {
                UvtLog.Error($"[Vertex AO] GPU bake stalled: {what} did not complete " +
                             $"within {kReadbackTimeoutSec:F0}s — releasing buffers.");
                bool cancelled = phase == Phase.Cancelling;
                phase = cancelled ? Phase.Cancelled : Phase.Done;
                Cleanup();
                if (!cancelled) onError?.Invoke($"GPU {what} timed out.");
            }

            void Cleanup()
            {
                EditorApplication.update -= Tick;
                if (reloadLocked) { reloadLocked = false; EditorApplication.UnlockReloadAssemblies(); }

                ReleaseBuffers();
                reading = null;
                answers = null;
                tree = null;
                faceNormals = directions = null;
                // No worker is left running here: only Building and Correcting have one, and a cancel waits for it.
                geometry.Release();
                stop.Dispose();
            }

            void ReleaseBuffers()
            {
                gpuBvh?.Dispose(); gpuBvh = null;
                dirBuf?.Dispose(); dirBuf = null;

                if (slots == null) return;
                for (int i = 0; i < slots.Length; i++)
                {
                    slots[i].posBuf?.Dispose();
                    slots[i].normBuf?.Dispose();
                    slots[i].counterBuf?.Dispose();
                    slots[i].resultBuf?.Dispose();
                }
                slots = null;
            }
        }

        static ComputeShader FindComputeShader(string name) => ComputeShaders.Find(name);
    }
}
