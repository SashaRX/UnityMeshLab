# Engineering notes

These are notes for people who change Mesh Lab's code: how a part works, what was measured, what was tried and turned down. To learn how to use
the package, read the guide in `Documentation~/Guide` instead.

Each document is one of three kinds:

- **Reference**: true of the code today; a change of the code changes it.
- **Research**: a finished investigation. Its numbers are those of its date; it is kept so that nobody repeats it.
- **How to measure**: how to run a benchmark or take a capture again, and how to read the result.

Documents marked *(ru)* are in Russian, in whole or in part. The log of all experiments, by date, is [EXPERIMENTS.md](../EXPERIMENTS.md); read it
before changing the transfer pipeline.

## Transfer: UV2 of the lower LODs

| Document | What it answers | Kind |
|---|---|---|
| [BENCHMARK](Transfer/BENCHMARK.md) | What each metric of the bench means, which values stop a change, how to compare two runs of a sweep | Reference, how to measure |
| [COMPARISON](Transfer/COMPARISON.md) | How to compare transfer methods on frozen inputs without the editor's scene, and the Kamaz benchmark's variables | How to measure |
| [CAPTURE](Transfer/CAPTURE.md) | How to capture a transfer that went wrong and replay it | How to measure |
| [METRICS_AUDIT](Transfer/METRICS_AUDIT.md) | Where the pipeline's stages judge the same layout differently, and which of those are still open | Reference, part of it open |
| [REVERSE_UV](Transfer/REVERSE_UV.md) | How Reverse UV works, what it promises, how underlays are packed, how it compares with the forward transfer | Reference; the first points of its Contract and the sections named Historical describe earlier solvers |
| [INPUT_PRECISION](Transfer/INPUT_PRECISION.md) | Why models are reimported uncompressed before a transfer | Reference |
| [HIERARCHICAL_CASCADE](Transfer/HIERARCHICAL_CASCADE.md) *(ru)* | The plan the hierarchical atlas was built by, what it does not try to do, how to judge its run | Research (a plan carried out); How to judge a run is reference |
| [PERFORMANCE](Transfer/PERFORMANCE.md) | Where a transfer spends its time, which optimisations paid off and which were refused | Research |
| [MODERN_REPRO](Transfer/MODERN_REPRO.md) | What the modern furniture models showed, one by one: what was fixed and which attempts were refused | Research |
| [FURNITURE_RESEARCH](Transfer/FURNITURE_RESEARCH.md) | How a corpus of 80 furniture FBX files transfers and packs: its defects, the recovery steps taken in, the variants refused | Research |
| [SOURCE_UV_PACKING](Transfer/SOURCE_UV_PACKING.md) | Why xatlas dropped valid source triangles, and what to look at when xatlas is updated | Research, holds for the present patch |
| [LOD_UV_REVIEW](Transfer/LOD_UV_REVIEW.md) *(ru)* | Why one joint layout for all LODs was not taken over from another tool | Research |

## Remesh: Remesh & Bake

| Document | What it answers | Kind |
|---|---|---|
| [REMESH_AND_BAKE](Remesh/REMESH_AND_BAKE.md) | What each stage and setting does, how the code is laid out, what the limits are, how to check a change | Reference |
| [CAP](Remesh/CAP.md) | How holes are closed with planar Caps before the remesh, with the plan's data boundaries and controls | Reference |
| [BRIDGE](Remesh/BRIDGE.md) | How two rims are joined with a Bridge, and why two disks can be the wrong answer | Reference |
| [SOLID_RECOVERY](Remesh/SOLID_RECOVERY.md) | What happens when the voxel surface is not a clean solid, and why its cleanup has no area floor | Reference |
| [SURFACE_REFINE](Remesh/SURFACE_REFINE.md) *(ru)* | Why the simplified mesh is fitted to the source again, with which limits | Reference |
| [SIMPLIFY_TOPOLOGY](Remesh/SIMPLIFY_TOPOLOGY.md) *(ru)* | Why Trim and Simplify check the mesh's topology the way they do | Reference |
| [ATLAS_CONDITIONING](Remesh/ATLAS_CONDITIONING.md) | Why the mesh is scaled up before xatlas unwraps it | Reference |
| [FAILURE_CAPTURE](Remesh/FAILURE_CAPTURE.md) | What a captured failure holds, its file format, how to read it back | Reference, how to measure |
| [SURFACE_FIT](Remesh/SURFACE_FIT.md) | How surface fitting and the unwrap strategies were compared; two optimisations proposed and not made | Research |
| [CAP_RESEARCH](Remesh/CAP_RESEARCH.md) | Which ways to close a hole were considered, and the offline experiments on the way to the present one | Research |
| [CAP_FILL_COMPARISON](Remesh/CAP_FILL_COMPARISON.md) | How our closure compares with other libraries' hole filling on nine models | Research |

## Uv: the new atlas of Remesh & Bake

| Document | What it answers | Kind |
|---|---|---|
| [CHART_MERGE](Uv/CHART_MERGE.md) *(ru)* | How Merge charts works now, and the measurements behind its limits | Reference, then research |
| [XATLAS_DEFAULTS](Uv/XATLAS_DEFAULTS.md) | Why the xatlas settings have the defaults they have ([all measurements](Uv/XATLAS_DEFAULTS_BENCHMARK.csv)) | Research, the defaults are current |
| [SEAM_RESEARCH](Uv/SEAM_RESEARCH.md) *(ru)* | Which methods were tried to put seams where an artist would, what they scored, how a model is to be trained for it ([its data](Uv/LearnedSeamResearch/README.md)) | Research, still open |

## Native: the plugins

| Document | What it answers | Kind |
|---|---|---|
| [EMBREE_RAYS](Native/EMBREE_RAYS.md) | What runs its rays through Embree, how fast, and what falls back to C# | Reference |

Three notes on native code still stand one folder up: [REVERSE_QUERY_BACKEND](../REVERSE_QUERY_BACKEND.md),
[INTEL_LIBRARY_BENCHMARKS](../INTEL_LIBRARY_BENCHMARKS.md) and [EMBREE_COMPATIBILITY](../EMBREE_COMPATIBILITY.md).
