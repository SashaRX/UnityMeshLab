# GPU query batches of the bake: why these sizes

Why Remesh & Bake sends its GPU queries in bands of 262,144, what that gained, and what was tried around it. The code is
`Editor/Geometry/GpuBvh.cs` and `Editor/Remesh/RemeshBaker.cs`; how the bake itself works is in
[REMESH_AND_BAKE.md](../Remesh/REMESH_AND_BAKE.md).

Measured on 2026-10-05 and 2026-10-06 with Unity 6000.2.6f2, D3D11, GTX 980 Ti. The limits below are those in the code
today.

## The limits

| Limit | Value | Why |
|---|---|---|
| Projection batch, more than 1 GB of video memory | 262,144 queries, 28 MiB of buffers | 1.6 times faster than 65,536 |
| Projection batch, 1 GB or less, or unknown | 65,536 queries, 7 MiB | Room on small devices |
| Any single batch | 1,048,576 queries (`GpuBvh.MaxBatch`) | |
| Depth of the source tree | 47 levels (`TraversalStack` 48) | A deeper tree would silently miss hits, so the bake takes the CPU path |
| Wait for one readback | 120 s | A lost device would hold the bake for ever |

The bake keeps two bands. While the GPU answers one, a worker evaluates the band before it and builds the next. The
order of pixels, samples and bands is the same as on the CPU, so the maps do not depend on the band size.

## Measured: the size of a band

One bake of a textured bust: 1,997 target triangles, maps of 1,024, 9 samples per texel, dilation 64, 9,933,125 queries.
Three runs of each size, one after another in turn:

| Queries per band | Bake (ms) | Mean (ms) | Bands | Dispatches |
|---:|---|---:|---:|---:|
| 65,536 | 9225.89, 9015.93, 9070.48 | 9104.10 | 157 | 221 |
| 131,072 | 8820.07, 8873.18, 8870.32 | 8854.52 | 77 | 121 |
| 262,144 | 5161.97, 5211.83, 6569.59 | 5647.80 | 38 | 70 |

All nine sets of maps are equal byte for byte. From the dispatch to the readback callback a whole bake waits only 0.39
to 0.45 s, so the GPU was not what held it. Fewer bands mean fewer hand-overs between the worker, the GPU and the
editor's update.

## Measured: overlapping the GPU and the CPU

The same bake before and after two changes: the ray and its nearest-point fallback go in one dispatch, and a worker
runs while the GPU resolves.

| Run | One step after another (s) | Overlapped (s) |
|---|---:|---:|
| 1 | 24.694 | 9.230 |
| 2 | 24.445 | 9.024 |
| 3 | 25.310 | 9.023 |

The maps are equal byte for byte.

**Reading the times of a bake report.** `gpuBuildRequestsMs` and `gpuEvaluateMs` are the worker's own time.
`gpuResolveMs` and `gpuAoMs` include waiting. They overlap, so their sum is not the time of the bake. `gpuPipelineMs` is
the wall time of the bands, without preparation and the finish.

## Measured: Simplify on many cores

Simplify measures how far its result stands from the source. One model of 30,288 triangles with 210,626 in the voxel
mesh, two runs each:

| Version | Mean (s) |
|---|---:|
| One thread | 103.2 |
| Distance probes on all cores | 69.9 |
| And a vertex that did not move keeps its nearest point | 61.1 |

The result is equal byte for byte. Two rules keep it so:

- Probes run in windows of 8,192 faces and are summed in the old order (`RemeshSurfaceRefine`).
- **Edge flips stay on one thread.** A flip changes the neighbours that the next decision looks at. Running them side by
  side gives another mesh. They took about 10 s of the 61.

## Ideas from another lightmapper, not tried

Read on 2026-10-08 in the sources of [z3y/glim at d4fe3bc](https://github.com/z3y/glim/tree/d4fe3bc452fe62586af8ba3d18a952e1622a537a).
Nothing here was built or timed.

| Idea there | What ours has to keep |
|---|---|
| A compressed tree of eight children per node ([wrapper](https://github.com/z3y/glim/blob/d4fe3bc452fe62586af8ba3d18a952e1622a537a/tinybvh/wrapper.cpp)) | Nearest-point queries, normal and facing filters, the hit closest to a target, triangle numbers and weights, and our watertight triangle test |
| Shadow rays that stop at the first occluder ([core](https://github.com/z3y/glim/blob/d4fe3bc452fe62586af8ba3d18a952e1622a537a/shaders/includes/core.slang)) | Layers and alpha filtered during the walk. AO with a falloff and projection need the distance |
| Ray offsets scaled to float precision, and a probe for leaks along the texel ([ray](https://github.com/z3y/glim/blob/d4fe3bc452fe62586af8ba3d18a952e1622a537a/shaders/includes/ray.slang), [samples](https://github.com/z3y/glim/blob/d4fe3bc452fe62586af8ba3d18a952e1622a537a/shaders/adjust_samples.slang)) | The projection's cage. Do not move a projection hit because an AO probe moved its start |
| Coverage and working buffers kept on the GPU ([compaction](https://github.com/z3y/glim/blob/d4fe3bc452fe62586af8ba3d18a952e1622a537a/shaders/compact_visibility.slang)) | Materials are evaluated on the CPU today: their UV transforms, normal conventions, the walk across seams, sample order |

The last one may gain more than a faster tree, since most of the time is not spent in the GPU.

## How to compare a change here

Freeze the source, the target, its UVs, textures, cage and samples. Time the build and upload, the dispatch, the
readback, the evaluation and the whole bake separately. Compare the maps by hash. When they differ, compare hit faces
and weights, misses and fallbacks, leaks through thin walls, normal error and peak memory.
