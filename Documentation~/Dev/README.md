# Engineering notes

These are notes for people who change Mesh Lab's code: how a part works, what was measured, what was tried and turned down. To learn how to use
the package, read the [guide](../Guide/en/README.md) instead.

Each document is one of three kinds:

- **Reference**: true of the code today; a change of the code changes it.
- **Research**: a finished investigation. Its numbers are those of its date; it is kept so that nobody repeats it.
- **How to measure**: how to run a benchmark or take a capture again, and how to read the result.

Documents marked *(ru)* are in Russian, in whole or in part.

## Start here

| Document | What it answers | Kind |
|---|---|---|
| [DEVELOPMENT](DEVELOPMENT.md) | How to set up the package for work on it, the checks and tests, what CI does, how to build the native libraries | Reference |
| [ARCHITECTURE](ARCHITECTURE.md) | Which assembly and folder holds what, how a tab is made, how long work runs, how a mesh travels from the FBX and back, where native code is called, what is still untidy | Reference |
| [UI_GUIDELINES](UI_GUIDELINES.md) | How every tab looks and behaves: which control for what, sizes, colours, words, lists, keys | Reference |
| [EXPERIMENTS](EXPERIMENTS.md) *(ru)* | What was tried on the transfer, the remesh and their UV, by date, and why it was kept or dropped. Read it before changing the transfer pipeline | Research |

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
| [REVERSE_QUERY_BACKEND](Transfer/REVERSE_QUERY_BACKEND.md) | Why Embree inside Reverse UV made no whole run faster (removed since) | Research (2026-10-14) |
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

## Uv: the atlas of Remesh & Bake, the quality of a layout

| Document | What it answers | Kind |
|---|---|---|
| [LIGHTMAP_UV_QUALITY](Uv/LIGHTMAP_UV_QUALITY.md) | How the UV quality score is counted: formulas, weights, caps, which overlaps are allowed, what it does not see | Reference, how to measure |
| [CHART_MERGE](Uv/CHART_MERGE.md) *(ru)* | How **Merge islands** works now, and the measurements behind its limits | Reference, then research |
| [XATLAS_DEFAULTS](Uv/XATLAS_DEFAULTS.md) | Why the xatlas settings have the defaults they have ([all measurements](Uv/XATLAS_DEFAULTS_BENCHMARK.csv)) | Research, the defaults are current |
| [SEAM_RESEARCH](Uv/SEAM_RESEARCH.md) *(ru)* | Which methods were tried to put seams where an artist would, what they scored, how a model is to be trained for it ([its data](Uv/LearnedSeamResearch/README.md)) | Research, still open |

## Lod: LOD Gen

| Document | What it answers | Kind |
|---|---|---|
| [LOD_GENERATOR](Lod/LOD_GENERATOR.md) | How a LOD level is made and measured, what holds it above its triangle limit, how a run goes and levels are made again, where the code is | Reference |

## Collision

| Document | What it answers | Kind |
|---|---|---|
| [COLLISION](Collision/COLLISION.md) | How the Collision tab makes a collider and why, what each method measures on 23 real models, what a save does to collision already in the file, which ways were turned down | Reference; its measurements are of December 2026 |

## Prepare: from a model to a prefab

| Document | What it answers | Kind |
|---|---|---|
| [SURFACE_BINDING](Prepare/SURFACE_BINDING.md) | How the Colliders step puts a game's surface component on a collider, how it finds the surface and the asset, what to look at before a batch | Reference |

## Agents: Mesh Lab for AI agents and scripts

| Document | What it answers | Kind |
|---|---|---|
| [COMMANDS](Agents/COMMANDS.md) | How a program runs Mesh Lab's commands, why it has no server of its own, how a preview binds its apply, how to add a command | Reference |

## Surface: colours, normals, textures

| Document | What it answers | Kind |
|---|---|---|
| [VERTEX_PAINT](Surface/VERTEX_PAINT.md) | How vertex colours are computed from a stack of layers, how vertex and texture AO are baked, what the limits are | Reference |
| [FOLIAGE_NORMALS](Surface/FOLIAGE_NORMALS.md) | How foliage gets the normals of a smooth proxy: the stages, the maths, the coordinate spaces, what is refused | Reference, how to measure |
| [TEXTURE_PACKER](Surface/TEXTURE_PACKER.md) | How the channel packer reads and writes textures without holding the editor or losing a file, which files it takes, the traps with files it handles | Reference |

## Probes: light probe placement

| Document | What it answers | Kind |
|---|---|---|
| [LIGHT_PROBES](Probes/LIGHT_PROBES.md) | How the calculation works today: how a scene is read, where probes come from, what checks them, what is measured after a bake, which old ways are still in the code | Reference; its section on the old way is research |
| [TESTS](Probes/TESTS.md) | How to test a change of the placement: the structure tests, the stair matrix, two revisions on a real level, how to read the results | How to measure |
| [PLACEMENT_AUDIT](Probes/PLACEMENT_AUDIT.md) | What was wrong with the placement in December 2026, the scheme that replaces it, which of its steps are done | Research, part of it open |
| [PRIOR_ART](Probes/PRIOR_ART.md) | How Unity, other tools and papers place light probes, and what was taken from them | Research |

## Visibility: what the player never sees

| Document | What it answers | Kind |
|---|---|---|
| [VISIBILITY](Visibility/VISIBILITY.md) | How the Visibility tab decides that an object is never seen, why the rendered views alone are not enough, how to run its tests and benchmarks | Reference, how to measure |

## View: the canvas and the previews

| Document | What it answers | Kind |
|---|---|---|
| [VIEWPORT](View/VIEWPORT.md) | How the UV canvas and the 3D view draw, their limits, who destroys what, how to measure a repaint | Reference |
| [PREVIEW_EVENTS](View/PREVIEW_EVENTS.md) | What each change of a model, mesh, LOD or file does to the preview, and what it must keep | Reference |

## Fbx: the file

| Document | What it answers | Kind |
|---|---|---|
| [FBX](Fbx/FBX.md) | How an FBX is written, the rules of an FBX file, what a change to the writers must not break (units, axes and the root, sidecar and import marks, corner tags) | Reference |

## Native: the plugins and the GPU

| Document | What it answers | Kind |
|---|---|---|
| [NATIVE_RAYS](Native/NATIVE_RAYS.md) | The ray library `meshlab-rays`: how it works, what runs its rays through it, how fast, and what falls back to C# | Reference |
| [GPU_LIMITS](Native/GPU_LIMITS.md) | Why the bake's GPU queries go in bands of 262,144, what that gained, which ideas were not tried | Research (2026-10-05 and 2026-10-06) |
| [INTEL_LIBRARY_BENCHMARKS](Native/INTEL_LIBRARY_BENCHMARKS.md) | What ISPC, Embree and IPP gave when tried in packing and queries (removed since) | Research (2026-10-14) |
| [EMBREE_COMPATIBILITY](Native/EMBREE_COMPATIBILITY.md) | Whether Embree can give TriangleBvh's answers bit for bit, and what that costs (removed since) | Research (2026-10-14) |

## Tests: CI and its checks

| Document | What it answers | Kind |
|---|---|---|
| [EDITMODE_CI](Tests/EDITMODE_CI.md) | How CI runs every EditMode test in shards, what fails a run, how to run it by hand, how the runners keep memory | Reference |
| [COLLISION_PREVIEW_6000_7](Tests/COLLISION_PREVIEW_6000_7.md) | Collision preview cache, Undo, import and cancellation checks on Unity 6000.7.1f1; scene-dialog investigation | Validation plan |
| [GRAPHICS_API](Tests/GRAPHICS_API.md) | How to check the editor and the shaders on every graphics API, what is known to fail on Vulkan | How to measure |
| [SONAR](Tests/SONAR.md) | What SonarQube scans, which findings block, how coverage of main is measured | Reference |
