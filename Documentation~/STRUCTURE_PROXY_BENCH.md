# Structure Proxy bench (2026-12-03)

Goal: a far-LOD proxy of a building with a few hundred triangles whose silhouette
matches the source; detail goes into the bake. Every number below is the mean
silhouette error over 25 orthographic views (8 azimuths × 0/20/45° plus top) with
the object 64 px wide (`Tools~/StructureProxyBench/silhouette.py`): pixels the
proxy misses plus pixels it adds, relative to the source's pixels.

Calibration on the office fixture (`reviewed-source.bin`, 14 224 triangles):
the user-approved r31 proxy (201 triangles, Python prototype, reviewed regions)
scores **1.13 %**, its convex hull 11.3 %, its bounding box 26.8 %.

## Setup

- `Tests/Editor/StructureProxyBenchRunner.cs` runs each variant through
  `RemeshPipeline.Run(Remesh → Simplify)` on imported models (only with
  `-meshlabStructureProxyBench CASES.json`) and writes source and candidates as
  `.bin`; `score_bench.py` scores them. Only the FBXs were copied, materials are
  placeholders: geometry only, no bake was evaluated.
- Seven buildings from the game project: OfficeBuilding_A, OfficeBuilding_D,
  GarageBlock_A, ParkBuilding_A, PoliceDepartment_A, Univer_A, Building_D_Ruins
  (2 348 – 330 568 source triangles).
- `px` = largest source extent / 64 (0.33 – 0.94 m on these models). `-pxK`
  variants set `CellSize` K·px/2, `ContourTolerance` K·px, `PlaneDistanceTolerance`
  K·px/4, `PlaneAngleDegrees` 5K, `MinimumComponentArea` (K·px)², openings up to
  12 m² / 5 m closed. `-cert` adds bounded-boundary cleanup and coarse shell at a
  surface error of K·px instead of 55 mm.

## Results (round 3, all seven models)

| Variant | Mean error | Median triangles | Failed |
|---|---|---|---|
| hull-120 (voxel hull) | 14.1 % | 146 | 0/7 |
| hull-300 | 9.5 % | 870 | 0/7 |
| lod0 voxel + simplify, target 300 (ignored) | 2.7 % | 6 538 | 0/7 |
| sp-planar, defaults | 0.7 % | 16 169 | 1/7 |
| **sp-planar-px1** | **1.3 %** | **1 358** | 3/7 |
| **sp-planar-px2** | **3.2 %** | **745** | 1/7 |
| sp-envelope, defaults | 9.2 % | 3 831 | 0/7 |
| sp-envelope, openings closed | 7.1 % | 3 017 | 0/7 |
| sp-envelope-px0.5 / px1 / px2 | 6.9 % | 1 294 – 1 450 | 0/7 |
| sp-envelope-px1-cert / px2-cert | 6.9 – 7.0 % | 1 215 – 1 302 | 0/7 |

Per model, sp-planar-px2: office-a 2.0 %/890, office-d 3.2 %/678, garage 3.7 %/87,
park 2.2 %/396, police 3.4 %/813, univer 4.4 %/904, ruins failed.

Top-down extrusion prototype (`extrude_proxy.py`: top and bottom height maps,
regions by source roof plane, outlines simplified to 1 px, prisms), min region
4 px²: office-a 3.1 %/515, office-d 3.5 %/192, garage 3.7 %/108, park 3.9 %/869,
police 4.9 %/572, univer 8.1 %/1 254, ruins 6.0 %/1 592. On the approved office
fixture 2.15 %/356 against the approved 1.13 %/201.

## Findings

1. **Planar reconstruction with pixel-scale tolerances is the best Structure
   Proxy mode.** The defaults are centimetre-accurate (`ContourTolerance` 0 means
   contours are never simplified), hence 13 000 – 130 000 triangles and budget
   refusals. At 1–2 px it keeps 1.3 – 3.2 % at roughly 400 – 1 400 triangles.
2. **Its failures are one patch refusing the whole build**: "Simplified contours
   intersect; reduce contour tolerance". The envelope path retries such a patch
   at tolerance 0 (`ExactContourRecovery`); the planar path has no fallback.
3. **The persistent envelope loses geometry systematically**: error is almost
   all *miss* (a thin rim around the whole silhouette: curbs, cornices, ledges
   are not selected) plus roof openings, since openings are filled on facades
   only. Tolerances and certification hardly move it (6.8 – 7.0 %); coarse shell
   and bounded cleanup save 5 – 10 % of triangles and never change the error.
   By default (limits 0) facade openings are never closed, so windows become
   see-through holes.
4. **Extrusion** is the cheapest on simple blocks (garage 108, office-d 192
   triangles) but fills colonnades and recesses top to bottom (error is mostly
   *extra*); on complex buildings it is worse than planar-px2.
5. None reaches the approved level (≈1 % at ≈200 triangles) automatically yet.

Raw outputs: `D:\Temp\UnityMeshLab-StructureProxy\bench\r1..r3` (not in git).

## Rounds 4–6: planar fixes and element-wise hierarchy

- A plane whose simplified contour crosses itself is retried at half the tolerance,
  then at 0 (`EmitWithContourFallback`): planar failures 3/7 → 0/7.
- Per-plane morphology (`MaximumGapWidth` closing, `MinimumFeatureWidth` opening):
  px1 + 2 px closing + 1 px opening: 4.4 % at a median 436 triangles (px1 alone
  1.8 % / 1 680). The triangle count drops a lot, but thin reveals and cornices go
  with it, and the plane sheets still do not meet.
- `HierarchicalElements` (`StructureProxyHierarchy`): the capture is split into the
  connected pieces of each renderer; pieces under 1 px are dropped, compact pieces
  under 6 px (12 px if repeated) become boxes with the sides against the structure
  removed, and the rest goes through planar. Without morphology: 1.75 % at a median
  3 099 triangles (planar 1.78 % / 1 680). Hundreds of boxes (138 – 713 per
  building) cost more triangles than they save; the fire escape becomes a cloud of
  boxes. As implemented it is not a win.
- The bench runner now renders each mesh in Unity (`source.png`, `<variant>.png`);
  `compose_renders.py` stacks them with triangle counts and errors.
