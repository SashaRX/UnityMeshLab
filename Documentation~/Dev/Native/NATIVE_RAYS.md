# The ray library (`meshlab-rays`, `TriangleRays`)

Ray and nearest-point queries over a static triangle mesh in a native library of the package's own, with `TriangleBvh` in
C# as the fallback. The library was a wrapper of [Intel Embree 4.3.3](https://github.com/RenderKit/embree) from 2026-12-09
to 2026-12-24. Embree's licence (Apache-2.0) is one the Unity Asset Store refuses, so a kernel of ours answers the same
entry points since.

## What it is

- `Native~/src/meshlab_rays.cpp` is the C ABI (version 4, unchanged): the scene, its holes, which triangles a query takes.
  `Native~/src/rays/` is the kernel:
  - `build`: a binary tree by a binned surface-area heuristic (Wald 2007), its lower subtrees built on the cores. The same
    tree whatever the number of threads.
  - `tree`: that tree collapsed to four children a node, four triangles a leaf block, and the three queries over it. A node
    or a block is tested at once in four floats.
  - `simd4.h`: those four floats, SSE2 or NEON. Both are in every x86-64 and arm64 processor, so one build runs everywhere.
- No ray slips between two triangles that share an edge: the test is that of Woop, Benthin and Wald (2013). It holds only
  while every operation is rounded alike in both triangles, so **a fused multiply-add breaks it**: the build turns them off
  (`-ffp-contract=off`), and `rays_tree_test` fails with them on.
- Built by **Build Native Libraries** on Windows, Linux and macOS (x86-64 and arm64 in one file) and committed to
  `Plugins/`. Editor only (the plugin's import settings leave player builds out).
- `Editor/Core/TriangleRays.cs`: `TriangleRays.Build(vertices, triangles, cancel)` gives a tree on the plugin when it loads
  and the mesh is valid, else a `TriangleBvh`; `Occluded`, `Raycast`, `FindNearest` answer the same on either. Any thread;
  one tree serves many threads at once. `TriangleRays.UseNative = false` turns the plugin off for new trees (tests,
  comparisons); the user turns it off in Project Settings ▸ Mesh Lab ▸ Debug ▸ Fast Ray Queries (per user, EditorPrefs,
  `Editor/Settings/RayBackendSetting.cs`), which also says whether the plugin loads on the machine. The log says once which
  one runs (`Rays: meshlab-rays plugin.` / `Rays: managed TriangleBvh …`).
- Answers: triangles are hit from either side, a hit at a ray's very end is none, both as in `TriangleBvh`. At a tie the
  plugin names the triangle of the lowest number. Occlusion and hit distances agree with the managed tree but for a few in a
  million, at grazing edges. A caller that needs TriangleBvh's own answer bit for bit (the Burst kernels' equivalence rule,
  Reverse UV's exports) keeps its `TriangleBvh`.

## Speed and answers against Embree

Time against Embree 4.3.3 as the package shipped it (1: the same, 2: twice as long). A 4-thread Xeon 2.3 GHz in the cloud,
300,000 queries of a kind, the best of five rounds, one thread and four.

| Scene | Triangles | Segment free | Rays over a hemisphere | Closest hit | Nearest point | Build, Embree | Build, ours |
|---|---:|---:|---:|---:|---:|---:|---:|
| Level | 388,064 | 1.6–1.7 | 1.6 | 1.2 | 0.6–0.7 | 39 ms | 97 ms |
| Large level | 1,165,664 | 1.7–1.9 | 2.0 | 1.4–1.7 | 0.7–0.8 | 142 ms | 316 ms |
| Dense model | 200,000 | 1.3 | 1.2–1.3 | 1.4 | 0.4 | 19 ms | 45 ms |
| Sponza | 262,267 | 1.7–1.8 | 1.3–1.4 | 1.2–1.3 | 0.4 | 32 ms | 70 ms |

Embree tests eight floats at once where the processor has them. The nearest point is faster here because with Embree each
triangle it walked to was measured one at a time.

Of the 300,000 answers of each kind no occlusion differs from Embree's on any scene, and no closest hit or nearest point on
the first three. On Sponza 6 closest hits and 4 nearest points differ, on slivers, and there exact arithmetic sides with
Embree. Rays aimed at the edges of a closed model from inside: Embree let 0.7 % out, ours none of 970,757.

Measured with a bench on the branch `claude/ray-backend-bench` (`Tools~/RayCompare`), which also has tinybvh and a Burst
kernel in it.

## Speed against C# (Tools~/RayBench, outside Unity)

TriangleRays on the plugin against TriangleRays on TriangleBvh, .NET 8 on the same machine, the same triangles and queries.
Unity's editor runs C# on Mono, several times slower than .NET 8, so the managed column is the better case for C#.

| Scene | Query | C# 1 thr | plugin 1 thr | × | C# 4 thr | plugin 4 thr | × | Answers |
|---|---|---:|---:|---:|---:|---:|---:|---|
| level 0.4M (388,064 tris) | build | 498 ms | 113 ms | 4.4 | | | | |
| level 0.4M | occluded (1,000k) | 2068 ms | 374 ms | 5.5 | 562 ms | 106 ms | 5.3 | all alike |
| level 0.4M | closest hit (1,000k) | 3207 ms | 460 ms | 7.0 | 868 ms | 145 ms | 6.0 | 1 differs |
| level 0.4M | nearest point (1,000k) | 5940 ms | 2393 ms | 2.5 | 1361 ms | 505 ms | 2.7 | 778 differ |
| level 0.4M, props alpha-tested | occluded (1,000k) | 1895 ms | 352 ms | 5.4 | 566 ms | 110 ms | 5.2 | 2 differ |
| level 1.2M (1,165,664 tris) | build | 994 ms | 320 ms | 3.1 | | | | |
| level 1.2M | occluded (1,000k) | 2779 ms | 422 ms | 6.6 | 790 ms | 137 ms | 5.7 | 1 differs |
| level 1.2M | closest hit (1,000k) | 4602 ms | 760 ms | 6.1 | 1249 ms | 185 ms | 6.8 | 2 differ |
| level 1.2M | nearest point (1,000k) | 8279 ms | 3543 ms | 2.3 | 2469 ms | 814 ms | 3.0 | 963 differ |
| model 0.2M (200,000 tris) | build | 147 ms | 51 ms | 2.9 | | | | |
| model 0.2M | occluded (500k) | 3324 ms | 433 ms | 7.7 | 763 ms | 127 ms | 6.0 | all alike |
| model 0.2M | closest hit (500k) | 1433 ms | 247 ms | 5.8 | 405 ms | 59 ms | 6.9 | all alike |
| model 0.2M | nearest point (500k) | 3793 ms | 1343 ms | 2.8 | 1170 ms | 338 ms | 3.5 | all alike |

The level is a 200 m ground, 196 rooms of thin walls with doorways and ceilings, and boxes and lumpy spheres as props;
segments run from a point under 3 m to an eye at 1.7 m up to 30 m away (Visibility's lines).

The nearest points that differ are two triangles all but as far: C# rounds the distance at the coordinates of the level,
the plugin near the point. On a like scene the triangle Embree and C#'s test chose was up to 0.014 mm further than the
nearest, the plugin's 0.00006 mm.

The first wrapper passed a `SafeHandle` on every call: its reference count, shared by every thread, cost the 4-thread runs
a third of their speed and more (55 ms became 322 ms). The queries now pass the bare pointer and keep the owner alive
around the call (`GC.KeepAlive`); `Dispose` must come after the last query.

## The plugin against Burst in Unity (Visibility, real levels)

The table above sets the plugin against the managed walk. In the editor, without the plugin, Visibility casts its lines in
the Burst kernel over `TriangleBvh` (`VisibilityBurstRays`), so that is the comparison that decides. `VisibilityRayBench`
(`Editor/Diagnostics/`) runs the analysis on one captured scene over each path, the same eyes, points and settings, the
GPU views off so every line is a ray: per run the tree's build, the casting, the whole run and the process's memory peak;
per path the class of every object (Visible, Mostly hidden, Never seen, Under the ground), and between two paths the objects
judged differently, a false Never seen first. A run that did not take the path asked (the plugin missing, the Burst kernel
not compiled or falling to its managed copy) is marked invalid and fails the bench: a fallback never counts as a result.

`Tools~/run-visibility-ray-bench.ps1` runs it in batch on copies of the levels (the originals hashed before and after,
the copies deleted at the end):

```
pwsh -File Tools~/run-visibility-ray-bench.ps1 -ProjectPath <game project> `
  -UnityPath 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' `
  -SceneSet 'Assets/…/Level_Plan.unity', 'Assets/…/<police station>.unity' -Output D:\Temp\VisibilityRayBench
```

No results yet: the levels are only on the game project's machine.

## Where it helps, and where not

The query itself is only part of a tool's time. The earlier experiment (`../Transfer/REVERSE_QUERY_BACKEND.md`, 2026-10) found Embree
discovery fast in isolation and no faster for Reverse UV as a whole: packing dominates there. Each tool moves to
`TriangleRays` in its own change, measured on its own run.

| Tool | Queries | Today | Moved |
|---|---|---|---|
| Visibility, walking read | wall segments (rooms behind doors, parkour) | `TriangleBvh.Occluded` on workers | **yes** (`VisibilityWalls`) |
| Visibility, analysis | point-to-eye lines, alpha-tested cutouts | Burst kernel over `TriangleBvh` (`VisibilityBurstRays`), GPU views first | **yes**: each line one occlusion query, holes in the plugin (`meshLabRaysCreateClipped`); Burst stays the path without the plugin |
| Light Probes | rays and nearest surface for candidates, spaces | Burst kernel over `TriangleBvh` (`ProbeBurstRays`), bit-for-bit rule | **yes** (the owner dropped the bit-for-bit rule for it): `ProbeGeometryIndex` queries a `TriangleRays`, a `ProbeSourceFilter` as a byte per triangle (`meshLabRaysIntersectAllowed1` / `NearestAllowed1`, a filter in the kernel), the ray's `MinRayDistance` as the least distance; a one-off `Func` filter walks the managed tree built on first use; Burst then C# without the plugin |
| Vertex AO | hemisphere rays; the face-area correction after every bake (GPU too) | GPU by default; CPU bake and the correction on `TriangleBvh` | **yes**: the CPU bake's rays and the correction (now an occlusion query: only whether something is in the way counts) |
| Remesh & Bake | texel rays (facing filters, closest to a target) and the nearest facing point where a ray misses | GPU by default; the CPU bake (no GPU, async readback missing) on `TriangleBvh.Raycast*Filtered` | **yes**, the CPU bake (ABI 4): `meshLabRaysIntersectFacing1` (a triangle whose normal turns along the facing direction is skipped unless it counts from either side), `meshLabRaysNearestFacing1`; closest to a target is three queries (on from the target, back from it toward the origin, a hair's breadth around it), the nearest taken. Normals and two-sided flags pinned once per bake (`TriangleRays.Facing`): passed as arrays per call they were copied each time and the filter ran no faster than C#. Outside Unity, one thread: closest-to-target 2.8 s → 0.3 s per 200k rays, nearest facing 2.3 → 1.2 s; the whole CPU bake 512² of a 40k-triangle sphere 2.75 → 1.8 s. Ties may name another triangle (198 of 1.2M texel rays, all grazing faces at the target) |
| Vertex Colors, a Lighting fill's Direct | a ray from each vertex to each light, against the model's own casters per LOD and the scene's around it | `TriangleBvh`, one per LOD, the scene's casters on `TriangleRays` | **yes**, both (`RemeshBeauty.SceneShadows`): an occlusion query, or the closest hit among the casters a light's culling mask takes. Not measured on its own; a vertex may differ at a tie, or where a caster the mask leaves out stands right against one it takes |
| Transfer, Collision measures, LOD distances | nearest point | `TriangleBvh.FindNearest*` | only 2.3–3.5×: last |

## Reproduce

`Tools~/RayBench/README.md`.
