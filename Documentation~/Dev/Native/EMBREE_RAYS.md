# Embree rays (`meshlab-rays`, `TriangleRays`)

Ray and nearest-point queries over a static triangle mesh through [Intel Embree 4.3.3](https://github.com/RenderKit/embree)
(Apache-2.0), with `TriangleBvh` in C# as the fallback. Added 2026-12-09.

## What it is

- `Native~/src/meshlab_rays.cpp` builds the library `meshlab-rays` (`meshlab-rays.dll`, `libmeshlab-rays.so`), separate from
  `xatlas-unity`. Embree is built from its pinned sources (FetchContent) and linked in statically with its internal task
  scheduler: the library needs no TBB or other runtime. Triangles only, no ray packets; SSE2 / SSE4.2 / AVX / AVX2 kernels
  chosen at run time. Editor only (the plugin's import settings leave player builds out).
- Built by **Build Native Libraries** on Windows and Linux and committed to `Plugins/x86_64/` like `xatlas-unity`. macOS is
  not built yet (a universal x86_64 + arm64 Embree needs its own set-up): there the queries stay in C#.
- `Editor/Core/TriangleRays.cs`: `TriangleRays.Build(vertices, triangles, cancel)` gives a tree on the plugin when it loads
  and the mesh is valid, else a `TriangleBvh`; `Occluded`, `Raycast`, `FindNearest` answer the same on either. Any thread;
  one tree serves many threads at once. `TriangleRays.UseNative = false` turns the plugin off for new trees (tests,
  comparisons); the user turns it off in Project Settings ▸ Mesh Lab ▸ Ray Queries ▸ Use Embree (per user, EditorPrefs,
  `Editor/Settings/RayBackendSetting.cs`), which also says whether the plugin loads on the machine. The log says once which one runs (`Rays: Embree …` / `Rays: managed TriangleBvh …`).
- Answers: triangles are hit from either side, as `TriangleBvh` hits them. Occlusion and hit distances agree with the managed
  tree except at ties (a ray through a shared edge, a segment ending on a face): 1 and 5 of a million in the bench below.
  A caller that needs TriangleBvh's own answer bit for bit (the Burst kernels' equivalence rule, Reverse UV's exports) keeps
  its `TriangleBvh`.

## Speed (Tools~/RayBench, outside Unity)

TriangleRays on the plugin against TriangleRays on TriangleBvh, .NET 8 on a 4-thread Xeon 2.1 GHz (cloud), the same
triangles and queries. Unity's editor runs C# on Mono, slower than .NET 8, so the managed column is the better case for C#.

| Scene | Query | C# 1 thr | Embree 1 thr | × | C# 4 thr | Embree 4 thr | × | Answers |
|---|---|---:|---:|---:|---:|---:|---:|---|
| level 0.4M (388,064 tris) | build | 457 ms | 58 ms | 7.8 | | | | |
| level 0.4M | occluded (1,000k) | 2793 ms | 203 ms | 13.7 | 781 ms | 55 ms | 14.3 | all alike |
| level 0.4M | closest hit (1,000k) | 3713 ms | 335 ms | 11.1 | 1010 ms | 109 ms | 9.2 | all alike |
| level 0.4M | nearest point (1,000k) | 4346 ms | 2358 ms | 1.8 | 1176 ms | 779 ms | 1.5 | all alike |
| level 0.4M, props alpha-tested | occluded (1,000k) | 3211 ms | 234 ms | 13.7 | 812 ms | 61 ms | 13.4 | 2 differ |
| level 1.2M (1,165,664 tris) | build | 1061 ms | 159 ms | 6.7 | | | | |
| level 1.2M | occluded (1,000k) | 3713 ms | 235 ms | 15.8 | 1043 ms | 70 ms | 15.0 | 1 differs |
| level 1.2M | closest hit (1,000k) | 4941 ms | 428 ms | 11.5 | 1312 ms | 106 ms | 12.4 | 5 differ |
| level 1.2M | nearest point (1,000k) | 7060 ms | 3650 ms | 1.9 | 1666 ms | 890 ms | 1.9 | all alike |
| model 0.2M (200,000 tris) | build | 161 ms | 24 ms | 6.8 | | | | |
| model 0.2M | occluded (500k) | 2844 ms | 328 ms | 8.7 | 856 ms | 101 ms | 8.5 | all alike |
| model 0.2M | closest hit (500k) | 1381 ms | 135 ms | 10.3 | 380 ms | 50 ms | 7.5 | all alike |
| model 0.2M | nearest point (500k) | 3228 ms | 2313 ms | 1.4 | 805 ms | 594 ms | 1.4 | all alike |

The level is a 200 m ground, 196 rooms of thin walls with doorways and ceilings, and boxes and lumpy spheres as props;
segments run from a point under 3 m to an eye at 1.7 m up to 30 m away (Visibility's lines). Rays and builds are 7–16×;
the nearest point only 1.4–1.9× (Embree's point query walks its tree with our own triangle test, scalar).

The first wrapper passed a `SafeHandle` on every call: its reference count, shared by every thread, cost the 4-thread runs
a third of their speed and more (55 ms became 322 ms). The queries now pass the bare pointer and keep the owner alive
around the call (`GC.KeepAlive`); `Dispose` must come after the last query.

## Embree against Burst in Unity (Visibility, real levels)

The table above sets Embree against the managed walk. In the editor, without the plugin, Visibility casts its lines in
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
| Light Probes | rays and nearest surface for candidates, spaces | Burst kernel over `TriangleBvh` (`ProbeBurstRays`), bit-for-bit rule | **yes** (the owner dropped the bit-for-bit rule for Embree): `ProbeGeometryIndex` queries a `TriangleRays`, a `ProbeSourceFilter` as a byte per triangle (`meshLabRaysIntersectAllowed1` / `NearestAllowed1`, an argument filter and the point query's callback), the ray's `MinRayDistance` as tnear; a one-off `Func` filter walks the managed tree built on first use; Burst then C# without the plugin |
| Vertex AO | hemisphere rays; the face-area correction after every bake (GPU too) | GPU by default; CPU bake and the correction on `TriangleBvh` | **yes**: the CPU bake's rays and the correction (now an occlusion query: only whether something is in the way counts) |
| Remesh & Bake | texel rays (facing filters, closest to a target) and the nearest facing point where a ray misses | GPU by default; the CPU bake (no GPU, async readback missing) on `TriangleBvh.Raycast*Filtered` | **yes**, the CPU bake (ABI 4): `meshLabRaysIntersectFacing1` (an argument filter: a triangle whose normal turns along the facing direction is skipped unless it counts from either side), `meshLabRaysNearestFacing1` (the point query's callback); closest to a target is three queries (on from the target, back from it toward the origin, a hair's breadth around it), the nearest taken. Normals and two-sided flags pinned once per bake (`TriangleRays.Facing`): passed as arrays per call they were copied each time and the filter ran no faster than C#. Outside Unity, one thread: closest-to-target 2.8 s → 0.3 s per 200k rays, nearest facing 2.3 → 1.2 s; the whole CPU bake 512² of a 40k-triangle sphere 2.75 → 1.8 s. Ties may name another triangle (198 of 1.2M texel rays, all grazing faces at the target) |
| Transfer, Collision measures, LOD distances | nearest point | `TriangleBvh.FindNearest*` | only 1.4–1.9×: last |

## Reproduce

`Tools~/RayBench/README.md`.
