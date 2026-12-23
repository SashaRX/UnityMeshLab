# Architecture audit, December 2026

A pass over `Editor/` (476 files, about 180,000 lines) at `main` 1.2.354 for four
things: logic that sits in a tab and belongs in a library, duplicated functions and
classes, coupling between tools, and places that can be made faster. Each finding
names the files; the plan at the end orders the refactors as separate PRs.

Refactors keep behaviour: each PR says what it changes and what it cannot change.
Tabs are not public API (`AGENTS.md`); a library type keeps forwarding members when
it moves.

## How it was measured

- **Copy-paste:** a token detector over every `.cs` (identifiers and numbers
  normalised, 50-token windows, pairs across files), and a hash of every method body
  of 6+ lines, exact and normalised.
- **Helper copies:** every method name declared in 3+ files, read by hand.
- **Logic in tabs:** methods of 30+ lines in `Editor/Tools/` without a single UI call.
- **Coupling:** `Tools~/check_tool_dependencies.py`, plus every library file that
  names `UvToolHub`.
- **Drawing cost:** every `Draw*` / `On*GUI` / `OnDraw*` / `OnSceneGUI` scanned for
  scene, asset or mesh-array reads and LINQ.
- **Dead code:** non-public methods whose name occurs once in `Editor/` + `Tests/`.
- **Hashing:** Unity's `Vector3.GetHashCode` measured on probe-like lattices in .NET 8
  against the reference `UnityEngine.dll` (`Equals` there is `==` per component).

## What is already in good shape

- **Tool coupling.** `check_tool_dependencies.py`: 14 tool declarations, 0 violations.
  No tab names another tab's type.
- **Copy-paste of logic is rare.** The only identical method bodies across files are
  `ComputeMeshDiagonal` (below) and two preview helpers. Every other match of the
  detector is a list of field copies (`CopyEntryFields`, settings resets, CSV rows).
- **Mesh checks are one implementation.** Cleanup, Prepare and Prefab Builder count
  degenerate, duplicate and unused geometry through `MeshValidation` and
  `MeshHygieneUtility` (which forwards to it); naming goes through `MeshNaming`;
  shells and welds through `DisjointSet` almost everywhere.
- **Drawing.** No tab reads the scene, the asset database or a mesh's arrays per frame:
  the hits of the scan are cached arrays (`RdUvCached`, `GetTrianglesCached`), plain
  data structs (`shape.triangles`, `level.triangles`) or LINQ over a handful of rows.

## Findings

### F1. Prefab Builder repeats four other tabs (product level)

`PrefabBuilderTool` (1,840 lines, the last legacy `IUvTool` with its own sections)
has sections that other tabs also have:

| Prefab Builder section | Elsewhere | Shared code | Really duplicated |
|---|---|---|---|
| Build Pipeline → Generate LODs | LOD Gen | `LodPipelineOps` | yes: the same generation |
| Split / Merge | Cleanup (identical rows) | `MeshSplitMerge` | yes: ~120 lines of UI, twice |
| LOD Levels (transitions, move a renderer, add / remove a level, ↻ Regenerate) | nowhere | `LodGroupUtility`, `LodPipelineOps` | no |
| Collision (assign to the root collider, hide `_COL` renderers, bake offsets, sidecar placement) | nowhere (Collision makes colliders) | `LodHierarchy`, `FbxCollisionPlacement` | no |
| Hierarchy → Normalize | Cleanup Fix Scene, `LodHierarchy` | partly | `NormalizeHierarchy` (154 lines) |
| Build Pipeline → Validate | Prepare (`ModelValidation`) | no | its own 4 checks, and they gate the save |

A first reading counted LOD Levels and Collision as copies of LOD Gen and Collision;
read row by row they are not, and they stay.

**Decided (2026-12-09):** Prefab Builder keeps only what no other tab does:
Generate LODs and Split / Merge leave it; LOD Levels, Collision, Validate, the mesh
entries, edge analysis, problem areas and the save stay.

### F2. Logic that lives in tabs

| Tab file | Method(s) | Lines | Belongs in |
|---|---|---|---|
| `CleanupTool.cs` | `ScanMaterials`, `FixMaterials` | 370 | `Editor/Cleanup/` library (or Prepare steps) |
| `CleanupTool.cs` | `ScanColliders`, `CheckColliderMesh`, `FixColliders` | 260 | same; collider rules are also in `ColliderStep` |
| `CleanupTool.cs` | `ScanScene`, `FixScene`, `FixApplyAttributes` | 300 | same |
| `PrefabBuilderTool.cs` | `NormalizeHierarchy`, `NormalizeChildScales`, `GroupMeshChildrenByMaterial` | 280 | `LodHierarchy` (it already has `MoveRootMeshToChild` / `SortChildrenAsLods`, which this copies in part) |
| `TextureAoBakePanel.cs` | `EncodeTgaRle` | 31 | `TextureAssets` (every image encoding lives there) |
| `VertexColorBakingTool.cs` | `CollectAdditionalOccluders`, `KeepNearestOccluders`, `Collect*CollisionOccluders` | 230 | the baking library, beside `VertexAOBaker` |
| `CollisionMeshTool.cs` | `ReportHulls`, `MakeConvex`, `MakeSimplified` | 110 | `CollisionMeshBuilder` / the new `Editor/Collision/` |

`CleanupTool` is the largest case: about 900 lines of scan-and-fix logic that no
other tab, test or batch run can reach, where Prepare's checks and steps can be run
from `PrepareBatch`.

### F3. Libraries that call the hub window

Six library files call `UvToolHub.OriginalPreviewMaterials` (a static on the
window class): `LodHierarchy`, `LodGroupUtility`, `MeshSplitMerge`,
`FbxStructureWrite`, `SourceTextureUvMetric`, `TextureChannelPackerWindow`, plus
`MeshLabProjectSettings` → `UvToolHub.OpenWithTool` / `NukeAllSidecarsStatic`. The
dependency points the wrong way (library → window). `OriginalPreviewMaterials` only
gathers preview layers; it belongs in a `PreviewMaterials` class in
`Editor/Framework/`, with the hub forwarding to it.

### F4. Duplicated helpers

| Helper | Copies | Where |
|---|---|---|
| `Finite(float / double / Vector2 / Vector3 / Vector4)` | 34 declarations in 25 files | Geometry, Uv, Diagnostics, Prepare, Mesh, Bench |
| 2-D `Cross` (float and double) | 13 | Uv (9), Geometry, Lod, Diagnostics |
| triangle `Area` (2-D / 3-D, signed / not) | 12 | Uv (9), Lod, Probes |
| 3×3 row-major `Det` / `Invert` / affine compare | 4 | `FbxNodeRename`, `FbxPolygonCopy.Affine`, `FbxSpaceFit`, `FbxNodeScale` |
| union-find on a raw `parent[]` | 2 (rule: `DisjointSet`) | `FoliageSurfaceSampler`, `ForwardUvRejectedCuts` |
| weld by exact position | 4 | `MeshGeometry.WeldPositions` (bit keys), `ShellFillSeams.WeldPositions` (`Dictionary<Vector3>`), `FbxMeshData.Weld` (`PositionKey`), `ForwardUvReference` |
| `ComputeMeshDiagonal` | 2, identical | `HierarchicalRepack`, `HierarchicalDiag` |
| `"_LOD" + i` name building | 12 sites | `LodPipelineOps`, `FbxExport`, `RemeshExporter`, `LodHierarchy`, `PrefabBuilderTool`, `CleanupTool` |
| a `_LOD\d+$` regex | 1 (rule: `MeshNaming`) | `PrefabBuilderTool.NormalizeHierarchy` |

Care points: the copies differ in precision (`(double)a.x * b.y` against float) and in
sign convention (`Area` signed or not, halved or not), so a shared helper keeps each
existing variant under its own name, never one "close enough" version.
`MeshNaming` accepts `[_-\s]LOD{N}`; the Prefab Builder regex takes only `_LOD{N}`,
so moving it to `MeshNaming` changes which names it keeps: that one is a behaviour
change and goes with F1.

### F5. Dead code

Non-public methods referenced nowhere (not by attributes, tests or `cref`):
`SpatialPartitioner.PartitionSizes`, `XatlasRepack.ComputeAdaptivePerturbStrength`,
`PerturbOverlapShellsUv0`, `ComputeShellUvAreaAbs`,
`GroupedShellTransfer.ComputeShellAvgNormal`, `ComputeShellStretchMedian`,
`AffineUv0ToUv2`, `FoliageNormalsPipeline.PreviewTargets`,
`VertexAOBaker.CreateGroundQuad`, `TriangleBvh.RayIntersectsAabb`,
`VisibilityScene.ListObjects`. `CheckerTexturePreview` / `ShellColorModelPreview`
`.TryGetOriginalMaterials` are used only by a test.

### F6. Layout of `Editor/`

- **72 files (42,400 lines) sit at the root of `Editor/`**, outside the folders the
  rest follows: the transfer core (`GroupedShellTransfer`, `HierarchicalRepack`,
  `HierarchicalApply`, `XatlasRepack`, `SymmetrySplitShells`, `Uv0Analyzer`,
  `UvShellExtractor`, …), Remesh (`Remesh*.cs`, 11 files), Foliage (4), Texture
  packing (8), baking (`VertexAOBaker*`, `SourceAoBaker*`). Moving them into `Uv/`,
  `Remesh/`, `Foliage/`, `Textures/` and `Baking/` keeps every GUID (the `.meta`
  moves with its file) and changes nothing at run time, but touches many lines other
  threads edit: one folder per PR, when nothing open touches it.
  Done for Remesh (`Editor/Remesh/`), Foliage (`Editor/Foliage/`), texture packing
  (`Editor/Textures/`) and baking (`Editor/Baking/`); the transfer core stays at the root
  until no open work touches it.
- **Very large files:** `GroupedShellTransfer.cs` 6,266 lines, `HierarchicalRepack.cs`
  3,749, `UvTransferWorkflow.cs` 3,050, `XatlasRepack.cs` 2,844, `FbxStructureWrite.cs`
  2,819, `VertexColorBakingTool.cs` 2,535, `UvToolHub.cs` 2,522, `CleanupTool.cs`
  2,288. Splitting by stage into partial classes (as `UvToolHub.*`, `LightProbes*`
  already are) is mechanical; it is worth it where a file is edited often.

### F7. Hashing of `Vector3` keys (performance)

Unity's `Vector3.GetHashCode` is `x ^ (y << 2) ^ (z >> 2)` over the float bits. On
positions on a lattice the low mantissa bits are all zero, so the hashes collide:

| Points | Distinct hashes | Average chain |
|---|---|---|
| 0.5 m lattice, 100 × 10 × 100 | 4,620 of 100,000 | 21.6 |
| 1 m lattice, 200 × 4 × 200 | 8,830 of 160,000 | 18.1 |
| 2 m lattice, 100 × 6 × 100 | 5,083 of 60,000 | 11.8 |

Every `Dictionary<Vector3, …>` / `HashSet<Vector3>` lookup then walks 10–20 entries.
Measured (insert + 5 lookups of each point, .NET 8): 405 → 77 ms on the 0.5 m
lattice, 436 → 127 ms on the 1 m one, 97 → 79 ms on 200,000 random mesh points,
with a comparer that keeps `Vector3.Equals` and hashes the three components'
bits (−0 as +0, every NaN alike, so equal keys still hash alike).

There are 45 such collections; the probe ones hold lattices: `ProbeOutdoorOptimizer`
(`_light`, `unitOf`, `Leans`, `byPosition`, `tried`, `mergeOf`), `ProbeLayout`,
`ProbeBakedPrediction`, `BakedProbeCheck`, `ProbeRun`; the UV ones hold mesh points
(`ReverseUvFrozenShells`, `ForwardUvExactFamilyProjection`, `UvShellTopologyRepair`,
`UvMirrorUnfold`, …). Equality is unchanged and a `Dictionary`'s order of entries does
not depend on hashes, so results stay bit for bit.

### F8. Other places that could be faster

- `CleanupTool.MeshChecks.OnDraw3D` rebuilds its line lists on every repaint; build
  them when the shown shapes change.
- `ShellFillSeams.WeldPositions` uses a `Dictionary<Vector3, int>` (F7) where
  `MeshGeometry.WeldPositions` uses bit keys; a `CancellationToken` overload of the
  latter would serve both (bit keys tell −0 from +0, so the switch needs that noted).
- The known slow paths are already measured and tracked elsewhere: FBX saves on the
  main thread (`FbxSavePhases`, the tab-saves job PR), the reverse transfer's native
  placement and envelope audits (`Dev/Transfer/PERFORMANCE.md`).

## Plan

In order; each line is one PR. "Waits" names the open work it would conflict with.

| # | PR | Risk | Waits |
|---|---|---|---|
| 1 | This document | none | — |
| 2 | F7: one exact `Vector3` comparer in Core, used by the lattice and mesh-point collections | low, bit-for-bit | Collision / reStruct files left out until their PRs land |
| 3 | F5: remove the dead methods | low | — |
| 4 | F3: `PreviewMaterials.Original` in Framework, the hub and six libraries call it | low | FBX save steps (only for `FbxStructureWrite`) |
| 5 | F4: `ComputeMeshDiagonal`, the raw union-finds → `DisjointSet`, `Finite` / `Cross` / `Area` into Core helpers, each variant kept | low | — |
| 6 | F4: 3×3 affine helpers for the FBX writers | low | reStruct |
| 7 | F2: `EncodeTgaRle` → `TextureAssets` | low | — |
| 8 | F2: Cleanup's materials / colliders / scene scan-and-fix → `Editor/Cleanup/` library with tests | medium | — |
| 9 | F2: occluder collection out of `VertexColorBakingTool`; collider reports into the collision library | medium | Baking PR 627 / 691, Collision PR 693 |
| 10 | F1: Prefab Builder trimmed: Generate LODs and Split / Merge out | product | decided |
| 11 | F6: root files into folders, one folder per PR; large files into partials | low, wide | a quiet window |
