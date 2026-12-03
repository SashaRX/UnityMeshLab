# Progressive reverse UV transfer (experimental)

Setup has a separate **Run Reverse UV** action. It starts at the highest included
LOD number and advances toward LOD0. The existing forward solver is unchanged.

## Contract

- **Normalize and repair coarsest LOD** builds one atlas across its included
  renderers in world space. Fragmented UV0 and rectangular source textures do not
  control this parameterization. Connected charts are retained where valid;
  collapsed, overlapping or excessively stretched faces get intrinsic triangle
  charts. Density is normalized per connected chart against its world surface
  area; already normalized coordinates within 0.1%, or within the area uncertainty
  implied by Float32 coordinate spacing, are preserved to avoid adding rounding
  noise. The geometric/UV quality gates still apply. Manual mode searches a uniform density that fits the requested
  square. Auto mode retains the requested texels per world unit.
- Preparation compares the normalized original placement with compact rectangle
  packing, using the **Rotate charts** and **Align charts to axis** Repack
  settings. Compact packing tests 0/90-degree placement; optional axis alignment
  uses sampled edge directions. Charts keep their metric and never undergo
  independent U/V stretching to fit a rectangle. Failed intrinsic rescue faces
  are stabilized at their final texel location before the seed is accepted.
- Each packing/cut candidate runs the complete coarse-to-fine chain. It must
  retain every inherited region and intentional overlap, density, per-face
  distortion and atlas size. Final output meshes also undergo independent metric
  validation. A refused candidate retains the validated normalized control;
  `seedPacking`, `seedChartRotation` and `seedPackingRefusal` record the choice.
  Preparation can therefore run multiple chains. Inherited placements remain
  fixed while subsequent LODs are projected.
  The original-placement trial preserves its reference median density for
  allocating new islands; one-ULP changes in that estimate can otherwise change
  downstream overlap classifications after a valid chart correction.
- Disable preparation to use an existing coarsest repack/UV2. Its combined atlas
  must be finite, nonoverlapping and have triangle anisotropy at most 4.
- Each next LOD projects onto the immediately preceding LOD's chart BVHs. Normal
  consistency, reach, affine interior probes, orientation and exact UV footprint
  coverage determine inheritance. A donor hole between probes is not considered
  covered. Equal-distance different charts are ambiguous.
- A correspondence graph distinguishes continuous edges, chart/UV seams,
  overlap-layer boundaries, open rims and nonmanifold adjacency. Each face keeps
  its root chart, connected group, previous donor and original input face.
  Rejected target faces can be subdivided along donor seams/rims projected into
  their own plane. Edge subdivisions propagate to incident target faces;
  material slots, UV0 and the remaining vertex channels are preserved/interpolated.
  New position samples use Float32; other packed channel formats/dimensions stay
  intact. Skin weights and blend-shape deltas are interpolated on owned copies.
  Numerically unrepresentable optional cuts are refused locally, without deleting
  the thin source face. Coincident incompatible donors remain ambiguous.
- Shared positions in one chart receive identical UV2 values when interpolation
  differs by less than 0.001 pixel. UV0 seams, materials and other vertex attributes
  survive; only UV2 conflicts split vertices.
- New or rejected faces receive a geometry unwrap. Local failures get separate
  intrinsic triangle charts. Connected new islands are placed in vacant texels
  across the complete chain, with conservative pixel padding, before growing the
  square. The search preserves holes inside existing islands; inherited
  coordinates remain fixed in pixels. One final square normalization applies to
  **every LOD**, including the seed.
- Refinement first establishes a valid uncut chain, then checks the complete
  inherited regions in original-face barycentric space, intentional overlaps,
  distortion, density and atlas size. An intermediate cut that harms a finer LOD
  protects the responsible donor faces and retries locally. Bounded trials retain
  the uncut chain if they cannot establish a safe refinement. Reports retain the
  refusal; candidate meshes are destroyed. This can cost several projection runs.
- Before seed preparation and projection, all inputs are cloned and exactly
  zero-area source-local triangles are removed from those detached copies.
  Double area arithmetic has no epsilon: nonzero thin faces remain. Nonfinite
  positions and meshes with no remaining faces are refused. Material slots
  (including empty slots), vertex streams, skin weights and blend shapes survive.
  Read/Write-disabled static meshes use an owned `MeshAccess` readable copy before
  cleanup; failed preparation releases every earlier copy. Readable skin/blend
  streams remain supported. Unreadable skinned/blend-shape inputs require
  Read/Write enabled because the shared readback cannot preserve those streams.
  Reverse UV leaves FBX files unchanged. The shared reader may temporarily
  reimport an unreadable model when MeshData is unavailable and restores its
  Read/Write setting.
- With **Prepare with ordinary Transfer**, Reverse first prepares included models
  whose importer still compresses, optimizes or welds meshes, as the forward
  pipeline does. That reimport changes the importer settings and resets the whole
  working chain (weld, symmetry, repack, Transfer and Reverse results) without
  undo, before the staged run starts. The **Run Reverse UV** button asks first
  when the reset would discard a result. Regrouping the existing forward result
  (preparation off) never reimports.
- Outputs are staged before replacing the visible chain. Failed validation or
  cancellation publishes no new chain. Temporary cleaned inputs and prepared seed
  meshes are destroyed on success, failure or cancellation.

## Intentional overlap

**Allow projected detail overlap** permits details to reuse parent light.
Shared-edge folds are still rejected. Previous layers take precedence over
projection distance, so a closer detail cannot reorder its parent layer.

Reports retain root chart, previous LOD/node/representative face, current layer and
every positive-area under/over face relationship. Each node's per-face overlap flags
and charts, chain keys and overlap relationships are saved, compactly (schema 3;
records of the earlier whole-report schema are read and rewritten on restore), in
the optional `reverseTransferJson` sidecar field where legacy topology replay
remains safe. Changed topology or UV2
seam splits require a mesh asset or new FBX export; see Current limits below.
Legacy pipeline mutations and sidecar replacement clear stale reverse metadata.
Supported sidecar/export paths retain the result's UV2 when the working mesh
already has UV2.

**Ordered lightmap baking is not connected yet.** Use unique UVs for current
production lightmaps. The overlap option evaluates light reuse and its ancestry;
it does not change Bakery or the bake server's write order.

## Diagnostics and benchmark

Every run is audited in memory before it publishes; incomplete bounded overlap
scans are refused. At the Verbose log level (Diagnostics → log filters) a successful
run also writes the audit JSON under `BenchmarkReports/ReverseUV/`, keeping the last
20; the benchmark writes every audit into its output override. A failed write is
logged and does not change the result. Reports contain face decisions, per-mesh
quality, complete per-LOD overlap classification, density extrema, atlas size and
local fallback counts.
Each node also records `sourceFaces` (output face to pre-cleanup input face) and
`removedSourceFaces`. Parent/overlay face indices continue to use output order;
resolve the parent's `sourceFaces` map to find its pre-cleanup face. These refer
to the input working mesh, whose face order may differ from the imported FBX.

**Tools → Mesh Lab → Diagnostics → Reverse UV — benchmark last capture** replays
the last frozen transfer capture in both overlap modes. A forward capture's target
becomes the coarse seed; its source becomes the fine target. The seed is prepared
from geometry. Trials use clones and do not modify scene or FBX assets. The summary
records refused trials as failures, separately from successful transfers.
Failures include the processing stage; degenerate geometry errors identify the
offending triangle. Final audits also reject excessive normalized UV distortion,
even when no overlaps are found.

Projection and seed preparation use one translated world frame near the coarsest
input. Matrix products and translation subtraction are computed in double before
rounding positions for the float BVH. This preserves world-unit reach, scale,
relative renderer positions and reflection winding while avoiding precision loss
from a model's world position. Output vertex positions stay source-local.
The low-level projection solver still rejects source-local zero-area triangles
before transformation; the workflow and benchmark clean detached inputs first.
Rounding cannot turn a collinear source face into an apparently valid triangle.
Errors distinguish source defects from projection-frame collapse and include vertex IDs.

The Kamaz_Typhoon capture on 2026-10-09 contains a valid 0.24-micrometre-wide
LOD1 face that collapses at a roughly 100-metre world position, and a separate
exactly collinear source face. Cleanup removes the latter on its working copy.
The earlier reported working face 6768 cannot be equated
with imported FBX face order after weld/processing. Exact captured triangles are
regression fixtures; this does not certify the whole Kamaz chain as successful.
Set `MESHLAB_REVERSE_KAMAZ` to the frozen probe directory and run
`ReverseUvTransferTests.FrozenKamazFullLodChainAfterCleanup` with
`MESHLAB_REVERSE_OUTPUT`. It exercises all five renderer meshes in LOD2 → LOD1 →
LOD0, three scene transforms and the imported identity frame, in both overlap
modes. `kamaz-trials.json` reports refusals rather than disguising them as accepted
transfers. The 2026-10-10 run removes one LOD1 face in each trial and prepares the
seed, but all eight trials still refuse projection: one scene frame collapses a
different thin face, and the other frames fail the strict UV stretch gate.
The 2026-10-11 metric-aware vacancy run at 512 / 10 texels-per-unit accepts both
policies in frames 1, 2 and 3. The two frame-0 shared-3D-frame refusals remain.

For isolated EditMode runs, set `MESHLAB_REVERSE_MANIFESTS` to semicolon-separated
manifest paths, `MESHLAB_REVERSE_OUTPUT` to the output directory, and run
`ReverseUvTransferTests.FrozenCapturesProduceIndependentReverseBenchReports`.
Without inputs this optional corpus test is skipped. Analytic tests cover three
levels, fragmented UV0, append placement, optional overlap, layer persistence,
seams, donor holes, ambiguity, transforms, cancellation, resource limits, raw
Float16/scalar UVs, materials, blend shapes, variable bone weights, source
immutability, sidecar persistence and repeatability. Workflow tests check checker
refresh, camera preservation and rollback after failure.
Set `MESHLAB_REVERSE_BASELINES` to corresponding semicolon-separated prior summary
paths to require every previously accepted pair and overlap policy to remain
accepted. Accepted audits are checked for invalid/degenerate/out-of-bounds UVs,
distortion, complete overlap scans, unexpected overlaps and finite density.
Exact Kitchen triangles also cover corner-order independence of the double
metric and refusal of float placement collapse without source geometry changes.

## Current limits

`Sew pieces cut for the atlas (experimental)` in Setup/Repack packs a flat surface
that was cut into pieces for a texture atlas (no tiling: every piece lies on the
same part of the texture, each its own shell) as one island, by the same code as
the mirrored halves below (`UvMirrorUnfold.Joins.Cut`). Two shells are joined where
they meet along an edge of the model that only those two faces use, the faces
across it lie within 5° of one plane and the edge lies on different UV0 on its two
sides; one shell is moved (turned over when it is mirrored in the atlas) so the
edge lies on its other side. A pair stays apart when the edges do not fit one
move or the moved piece would lie over the other. The move may make the piece up to twice larger or smaller (`MaxScale`): pieces of an atlas are seldom at one texel density, and the pack sets every island's density anyway.
Shells of one hand on the same UV0 across an edge were cut on purpose (junction
cuts, Symmetry Split) and stay apart; an edge split by a vertex on one side only is
not an edge the two share. The vertices at a cut differ in UV0, so they stay two:
the pack runs on a welded copy and its lightmap UVs are written back to the mesh as
it was, both vertices of a cut on one lightmap point. With both options on, a
mirror line's vertices are welded in the mesh as before and only a cut's stay two.

With either option on, `Cut narrow UV junctions` runs after the joins, on the
joined layout: a wall sewn from its pieces is a frame around a door only once it
is one island, and the pieces alone have no junction to cut. The pack then runs on
a copy with those cuts and the mesh takes its lightmap corner by corner
(`UvMirrorUnfold.TakeLightmap`), so a vertex on a junction cut becomes two and the
two vertices of a sewn cut share one lightmap point. Where nothing is joined the
junctions are cut as before. Index-based readers therefore
still see the pieces as separate UV2 shells that touch.

`Unfold mirrored halves (experimental)` in Setup/Repack packs the mirrored halves
of a flat surface as one island (`Editor/Uv/UvMirrorUnfold.cs`). Two shells are
joined where they meet along an edge of the model that only those two faces use,
the faces across it lie within 5° of one plane, the shells have opposite UV
handedness (one is a mirror of the other in UV0: the importer separates them
where the tangent turns over, Symmetry Split otherwise). One half is turned over
across the edge by a rigid move and laid against the other. Where the vertices on
both sides are equal in every channel but the lightmap's they are welded in the
mesh; where they differ (the tangent of an imported mesh) they stay two and share
one lightmap point, as at a sewn cut (`TakeLightmap`, `CloseCuts` for the LODs); a joined shell joins its own
mirrored neighbours next, so four quadrants become one island. A pair stays apart
when the unfolded half would lie over the other, or when the edges two groups
share do not fit one rigid move. A shell folded over itself, its halves on the
same UV0 and on the same vertices along the mirror line, needs no Symmetry Split:
its faces of each hand are taken apart along the fold first
(`UvMirrorUnfold.FoldParts`) and the join makes the fold's vertices one again.
Only the repack's work copy changes: UV0 as
authored is restored after the pack. Transfer and Reverse UV get the joined
island like any other; Reverse UV itself never joins two islands of the donor, it
only puts back together an island that came apart in the transfer. Skinned
meshes and meshes with blend shapes are left as they are. Off by default.

`Cut narrow UV junctions (experimental)` in Setup/Repack proposes cuts across
U/T/F/E/H/O/X/C branches and frame corners along paths of existing triangle
edges, including intermediate tessellation vertices. The shortest interior path
must cross a narrow join with a limited detour; the resulting regions must reduce
summed oriented bounding-box area by at least 15%. Repack
splits an owned work copy before xatlas; the authored UV0 corners and surface
geometry remain unchanged. It is disabled by default. Reverse trials compare
the complete cut chain with an uncut chain before applying either: every already
inherited face and intentional overlap must survive, per-face anisotropy must
not worsen beyond float roundoff, density must not drop and the atlas cannot
grow. A refused candidate keeps the baseline and displays the reason; an enabled
trial runs additional chains. The pattern planner itself uses existing edges;
the projection refinement handles target face interiors separately. Some seed
cuts are still refused in Cafe_Table when they harm the finer chain. Atlas vacancy
placement is shared by both the cut trial and its retained baseline.

Forward **Transfer only** inherits the already prepared donor atlas. It does not
run this splitter or repack the donor; enable the option before **Repack** / Full
Pipeline. Reverse is a standalone alternative and performs coarsest preparation
before projecting any finer LOD. Subsequent atlas vacancy placement uses rigid
translations; seed-packing rotations never relocate already inherited UVs.

The private `FrozenAssetChainsRetainBaselineAcceptance` test accepts imported
FBX paths through `MESHLAB_REVERSE_ASSET_PATHS`. Set
`MESHLAB_REVERSE_JUNCTION_CUTS=1` to exercise the cut workflow in both policies.
An optional `MESHLAB_REVERSE_BASELINE_TRIALS` points to the immutable
`asset-trials.json` of a prior commit: the current solver is then compared
directly with those recorded trials instead of rerunning the legacy solver.
Acceptance, finest inherited area and atlas size remain regression gates.

Legacy sidecar replay cannot recreate Reverse UV seam splits or deleted faces.
Saving such a result through a sidecar is refused explicitly; overwrite or export a
new FBX. Unchanged topology with an unambiguous position/UV0 mapping
can still use a sidecar. Imported legacy entries with unreplayable split UVs are
refused before modifying the mesh.

Projection checks competing nearest donors inside a continuous chart as well as
between charts. Coincident lobes with different UV correspondences become new UV;
shared edges with the same interpolated UV remain eligible. The tie scan shares
the projection comparison budget and supports cancellation. Density-driven seed
atlases have a minimum side of 16 pixels.

New captures record the source and target renderer frames independently. Older
captures require a unique source frame in their stage snapshots; missing frames
are reported as refused trials rather than silently replaced by the target frame.

This is a conservative projection prototype. Eligible triangles crossing donor
chart boundaries are split; incompatible correspondence, excessive local
arrangements, or cuts below Float32 precision retain new UV or the protected
uncut chain. Intrinsic rescue can create many islands. New
blocks use median seed density; density extrema are measured rather than assumed
equal. Unity's connected unwrap uses its internal margin; pixel padding governs
block borders and intrinsic rescue shelves, not every connected chart edge.

Preparation supports 50000 combined seed faces, each transfer input supports
250000 faces, and the UI limits the atlas to 8192 pixels. Projection, footprint and
overlap checks have comparison budgets. A failed independent intrinsic rescue is
rebuilt at its final atlas location using cyclic triangle bases, quarter-turns and
bounded sub-ULP translations inside its reserved texel rectangle. Nominal density,
inherited UVs and the stretch gate remain fixed; the final audit measures actual
Float32 density and distortion. If no representable placement passes, the triangle
is retained and publication is refused. Native unwrap runs on
the editor thread; projection runs on a worker with cancellation support.

Reverse is a standalone alternative to forward Transfer, available in Setup.
With seed preparation enabled it builds the last included LOD directly from
geometry; a prior forward pipeline is unnecessary. With preparation disabled,
provide a valid coarsest UV2/repack. Full Pipeline continues to run the forward
workflow. A coarse LOD can legitimately occupy less of the common atlas than
LOD0: finer-only details reserve space too. Filling 100% at a fixed texel density
and pixel padding is not guaranteed.

Next: improve safe local refinement acceptance on curved donors and numerical
limits of exceptionally thin imported geometry. Ordered overlap baking remains
separate work.

### Wooden_Box_Long precision regression

The supplied logs loaded `0a544f5` and stopped on a locally rescued LOD1 triangle.
The same failure family reproduces on the PRE-PROD FBX in a detached standalone
chain at `0596960`: corner order and repeated Float32 translations deform an almost
collinear nonzero LOD0 triangle. Reconstructing at the final reserved footprint
allows both overlap policies to pass independent metric/overlap audits, without
removing this face or changing imported geometry.

`ReverseUvSeamTests.FrozenWoodenBoxReverseStandaloneCompletes` accepts an optional
private input via `MESHLAB_REVERSE_WOODEN_BOX` (imported FBX asset path) and writes
both policy audits plus exact per-LOD geometry to `MESHLAB_REVERSE_OUTPUT`. At
32 texels/unit the geometry seed and final atlas are 512 square; finest inherited
area is 95.320%, worst anisotropy is 1.741, and there are no degenerate UVs or
unexpected overlaps. The overlap policy classifies three intended LOD1 pairs.
Manual 256 seed mode also completes with vacancy packing in both policies.

Independent rescue triangles are also checked *while choosing a vacancy*.
An already valid placement is kept exactly; metric-aware allocation is a retry
for lost precision or exhausted canvas capacity. Existing stabilization retains
its original Float32 phase spacing.
Their rectangle comes from the source triangle metric, with at least one texel
per dimension, so a UV that has already collapsed to a line cannot request a
zero-width box. The thinnest rescues are placed first and reoriented within that
box where necessary to retain Float32 precision. Failed placements reserve no
space. Larger canvases may be tried; the size limit, padding and stretch gate
still apply. Ordinary and inherited charts are not reconstructed or moved by
this step.

The frozen Kamaz test accepts `MESHLAB_REVERSE_KAMAZ_RESOLUTION` and
`MESHLAB_REVERSE_KAMAZ_DENSITY` (defaults 256 and automatic density), an optional
`MESHLAB_REVERSE_KAMAZ_FRAME` (0–3), and `MESHLAB_REVERSE_KAMAZ_WORKFLOW=1` to
exercise the actual original/compact seed selection. Set
`MESHLAB_REVERSE_KAMAZ_REQUIRED_FRAMES=1,2,3` to require successful audits in both
overlap policies, rather than merely recording trial outcomes.

This precision repair does not compact the seed atlas: the measured per-LOD UV
triangle area is only 7.34–8.37% of the 512 square at 32 texels/unit. Better seed
chart packing remains separate work. The complete Kitchen seed and the two
Kamaz frame-0 cases still refuse publication. In ordinary forward logs, vertex
coverage measures matched vertices; it does not certify nondegenerate UVs.

New-surface welding is scoped to each input renderer. Coincident surfaces from
different inputs retain independent unwrap topology; the overlap policy does not
permit accidental new-chart overlap. The regression checks both policies, no
intrinsic rescue on coincident quads, chart gutters and unchanged source meshes.
If a donor-seam trial loses a source face, protection stops and the already
validated baseline is retained instead of throwing while indexing missing pieces.

Reverse sidecar replay also checks current position/UV0 keys and per-submesh
triangle topology against the saved payload. Vertex and triangle reordering is
accepted when geometry, winding and material boundaries agree. Edited geometry
with the same vertex count is refused. Older reverse entries without saved
topology must be regenerated before they can be replayed.
