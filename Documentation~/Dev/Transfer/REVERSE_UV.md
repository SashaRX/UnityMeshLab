# Progressive reverse UV transfer (experimental)

UV2 Transfer has a separate **Run Reverse UV** action: Fine-tuning ▸ **Experimental** ▸
**Reverse UV: from the last LOD to LOD0**. It starts at the highest ticked
LOD number and advances toward LOD0. The existing forward solver is unchanged.

## Contract

Status: the first three points and those on donor-seam subdivision, new-face unwrap and refinement describe the earlier solver, which only the Reverse
benchmark and the tests still run. **Run Reverse UV** prepares with the ordinary Transfer, repairs whole shells, projects whole islands and packs
everything again: see [Current](#current-whole-shell-repair-and-full-shared-packing). Input cleanup, reimport and staged publication hold for both.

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
  packing, using the settings **Turn islands to fit** and **Straighten islands** of
  Repack Islands. Compact packing tests 0/90-degree placement; optional axis alignment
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
- With **Prepare with Transfer**, Reverse first prepares included models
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

**Details may overlap** permits details to reuse parent light.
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

### Underlays, seams and family packing

Status: October 2026, shipped (`ReverseUvNativeFamilyPacking.cs`). The invariants below are still required of every change to the packing.

Continuation of the progressive Reverse UV experiment on PR225. Baseline:
`eccca7d1439c7701b5a03790a763f3b140896b1b`. This is a separate coarse-to-fine
transfer workflow; a preceding ordinary forward Transfer is not required.

#### Problems reproduced

1. A newly introduced fine-LOD base and its raised detail were both independently
   unwrapped. Only the previous LOD was searched for a donor, so enabling overlap
   did not put the detail on its newly introduced underlay.
2. A raised detail sharing a rim with its underlay was rejected as though it
   were a coplanar duplicate. The two new overlap controls failed on the baseline.
3. Existing-edge junction paths depended on tessellation. Increasing the chart
   count did not prove that E/T/U/O/P/F/H/L/X/V/C had become compact pieces.
4. Reserving an entire family rectangle wasted holes and gaps. It prevented a
   small unrelated family from occupying the interior of a padded ring.
5. The initial footprint search performed expensive geometry validation for
   placements that could not improve its selected extent. The first complete
   corpus attempt was stopped; its partial results are not a full test pass.
6. Applying flat-frame cuts to a curved Tire_C chart reduced inherited coverage.
   These cuts now require a coherent nearly planar surface (1% span deviation,
   normal agreement of 0.99). Curved chart parameterization is a separate task.
   A clamped closest point on a neighbouring face is also excluded from same-LOD
   underlay projection: its lateral offset must fit 1% of projection depth.

#### Required invariants

- Geometry chooses the underlay; renderer order does not choose the layer.
- A projected corner takes its underlay's barycentrically interpolated UV.
  It is not assigned a nearby free packing cell. Interior and complete footprint
  checks reject projection across holes or unrelated charts.
- Newly introduced underlays participate in the current LOD's correspondence
  graph. Their support flag is persisted in the audit and Viewer provenance.
- Coplanar independent renderers are not invented as detail/underlay layers.
- Every inherited family, its descendants and its explicit overlays receive
  one rigid transform and one common scale during final packing.
- A retained region/chart number is not itself a packing family. Independent
  placements of disconnected region pieces must first be separated by actual
  geometric/UV corner connectivity within each surface. Explicit donor and
  ordered-overlay edges then join those components across the LOD chain.
- Only existing ordered overlap relations may survive packing. Intentional
  overlap must remain at its underlay coordinates, not merely somewhere inside
  the underlay's bounding box.
- A rejected optional projection restores its allocated independent UVs.
  Descendants of a restored underlay are restored too; unrelated accepted
  projections remain available.
- Source FBX and input mesh streams remain unchanged. New corners interpolate
  attributes on a detached copy and retain original face/barycentric provenance.

#### Implementation sequence

1. Remove exactly zero-area faces on detached inputs. Normalize and repair the
   coarsest LOD in the world metric, independently of UV0 texture aspect.
2. Before this atlas has descendants, extend candidate seams from reflex UV
   boundary corners through triangle interiors of nearly planar charts. Clip and triangulate locally;
   retain only area-complete subdivisions with a smaller sum of oriented boxes.
   Seams stop at the chosen boundary hit rather than continuing across unrelated
   areas of the island. Nearly coincident Float32 lines are deduplicated instead
   of producing tiny extra faces. A prospective seam that introduces a triangle
   below the final-coordinate precision reserve is skipped locally. Adjacent
   pieces may rejoin when their union is a compact rectangle.
3. Rotate new strip charts to their compact axis when rotation is enabled.
   Inherited charts are not independently rotated or recut by this preparation.
4. Project the next finer LOD, splitting target triangles at donor seams. Newly
   unsupported geometry gets the same strip preparation before chart allocation.
   Compose barycentric maps through both kinds of subdivision to the original
   pre-cleanup source faces.
5. In overlap mode, resolve new detail against current-LOD lower surfaces as well
   as the previous donor. Evaluate lower dependencies before interpolating UVs;
   check normal compatibility, ambiguity, stretch, winding, interior mapping and
   complete parent-layer coverage. Refused detail retains an independent chart.
6. Record actual same-LOD overlap edges. Form shared chart families for the whole
   chain, then pack the union of their triangle footprints. Conservatively dilated
   row masks protect gutters; empty regions inside a family can accept another
   family. All descendant and overlay coordinates move together.
7. Validate actual exported Float32 coordinates and source partitions. The
   existing metric, contact and cancellation gates remain active. Optional uniform
   final filling records its resulting density.

The final rigid-family placement uses the same source-local double-precision
metric as the export audit and Viewer. Both pre-move and post-move altitudes
below the configured texel boundary tolerance allow Float32 relative metric
drift; the absolute stretch limit, positive-area and overlap checks still
apply. Resolved triangles retain the 1% no-regression derivative gate. This
policy does not authorize a new overlap or an independent detail placement.

Alternative footprint orders have independent work and validation budgets;
preliminary tightening cannot consume their budgets before they start. Search
diagnostics record moved families, completed orders and exhausted work rather
than presenting a retained layout as successful footprint compaction.

The footprint pass currently improves an already valid rectangle placement at
the selected atlas size. It is not a proof of globally optimal packing. Projection
still requires the configured reach and normal agreement; unrelated or unsupported
detail is deliberately allocated separately. Flat-frame cuts are not applied to
strongly curved charts. General curved-chart distortion and
ordinary forward-transfer quality remain separately measured problems.

#### Research informing this design

- [xatlas implementation](https://github.com/jpcy/xatlas): chart construction and
  packing are separate stages; the packer rasterizes chart triangles and expands
  occupancy for filtering and padding. Independently submitting disconnected LOD
  pieces as UV meshes would not preserve a shared family as one packing item, so
  this pass rasterizes the complete family union. No external implementation was
  copied into the package.
- [Texture Mapping Progressive Meshes](https://hhoppe.com/proj/tmpm/): stable
  correspondence across resolutions matters alongside stretch. A dense LOD0
  atlas alone does not demonstrate a valid shared lightmap parameterization.
- [Texture Transfer During Shape Transformation](https://faculty.cc.gatech.edu/~turk/my_papers/texture_transfer.pdf):
  target triangles crossing texture seams need subdivision and barycentric
  transfer of the new vertices. Interpolating only existing target vertices
  cannot express a discontinuous donor chart.

#### Verification artifacts

Private model inputs remain outside the package. Replays and numeric reports
are under `_results~/reverse-family-packing-20261011/` in the working checkout.

- `overlap-baseline-fail`: the two new baseline failures (attached rim; new
  same-LOD underlay), alongside the existing suite.
- `compact-strip-controls`: 45 passing EditMode controls. Tests check each piece's
  compactness, complete source area, interpolated attributes, original input
  bytes, both overlap policies, renderer-order reversal, stacked parents and
  rigid family packing. Sparse T controls use three scales, rotation and reflection.
- `compact-strip-controls/strips-comparison.png`: actual Unity output before
  cuts, after cuts and after packing; used to catch unnecessary fragmentation and
  diagonal strips rather than judging chart count alone.
- `cafe-subdivision`: four audited full Cafe chains (seam splitting on/off,
  overlap on/off). The improved overlap trial retains all audited inherited area.
  This run precedes the final axis-alignment and seam-deduplication corrections.
- Full corpus, forward snapshots and final Kamaz results are recorded in the
  experiment log after completion; partial or cancelled runs do not count.

Latest private comparisons and remaining model failures are recorded in
[Forward against Reverse](#forward-against-reverse-on-three-models). Passing the analytic controls or inherited-area corpus gate does not
establish acceptable Kamaz exclusive packing or complete overlay correspondence.

## Diagnostics and benchmark

Every run is audited in memory before it publishes; incomplete bounded overlap
scans are refused. At the Verbose log level (**Log** at the top right of the window) a successful
run also writes the audit JSON under `BenchmarkReports/ReverseUV/`, keeping the last
20; the benchmark writes every audit into its output override. A failed write is
logged and does not change the result. Reports contain face decisions, per-mesh
quality, complete per-LOD overlap classification, density extrema, atlas size and
local fallback counts.
Each node also records `sourceFaces` (output face to pre-cleanup input face) and
`removedSourceFaces`. Parent/overlay face indices continue to use output order;
resolve the parent's `sourceFaces` map to find its pre-cleanup face. These refer
to the input working mesh, whose face order may differ from the imported FBX.

**Tools → Mesh Lab → Diagnostics → Benchmark Reverse UV - Last Capture** replays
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

**Sew cut pieces** (UV2 Transfer, Fine-tuning ▸ Experimental) packs a flat surface
that was cut into pieces for a texture atlas (no tiling: every piece lies on the
same part of the texture, each its own shell) as one island, by the same code as
the mirrored halves below (`UvMirrorUnfold.Joins.Cut`). Two shells are joined where
they meet along an edge of the model that only those two faces use, the faces
across it lie within 5° of one plane and the edge lies on different UV0 on its two
sides; one shell is moved (turned over when it is mirrored in the atlas) so the
edge lies on its other side. A pair stays apart when the edges do not fit one
move or the moved piece would lie over the other. The move may make the piece up to twice larger or smaller (`MaxScale`): pieces of an atlas are seldom at one texel density, and the pack sets every island's density anyway.
A piece laid against another has that one's density from then on, so a neighbour that did not fit it before is tried again.
Shells of one hand on the same UV0 across an edge were cut on purpose (junction
cuts, Symmetry Split) and stay apart; an edge split by a vertex on one side only is
not an edge the two share. The vertices at a cut differ in UV0, so they stay two:
the pack runs on a welded copy and its lightmap UVs are written back to the mesh as
it was, both vertices of a cut on one lightmap point. With both options on, a
mirror line's vertices are welded in the mesh as before and only a cut's stay two.

With either option on, **Cut narrow junctions** runs after the joins, on the
joined layout: a wall sewn from its pieces is a frame around a door only once it
is one island, and the pieces alone have no junction to cut. The pack then runs on
a copy with those cuts and the mesh takes its lightmap corner by corner
(`UvMirrorUnfold.TakeLightmap`), so a vertex on a junction cut becomes two and the
two vertices of a sewn cut share one lightmap point. Where nothing is joined the
junctions are cut as before. Index-based readers therefore
still see the pieces as separate UV2 shells that touch.

**Unfold mirrored halves** (the same fold) packs the mirrored halves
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
meshes and meshes with blend shapes are left as they are; a mesh imported with
quads keeps them. Off by default.

**Cut narrow junctions** (the same fold) proposes cuts across
U/T/F/E/H/O/X/C branches and frame corners along paths of existing triangle
edges, including intermediate tessellation vertices. A border vertex counts as a
corner only when it turns inwards by more than the rounding of its UV can bend a
straight border (`UvJunctionCuts.Border.Reflex`). The shortest interior path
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

**Transfer to LODs** inherits the already prepared donor atlas. It does not
run this splitter or repack the donor; turn the option on before **Repack Only** or
**Make Lightmap UVs**. Reverse performs its preparation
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
250000 faces, and a side of the atlas is at most 8192 pixels. Projection, footprint and
overlap checks have comparison budgets. A failed independent intrinsic rescue is
rebuilt at its final atlas location using cyclic triangle bases, quarter-turns and
bounded sub-ULP translations inside its reserved texel rectangle. Nominal density,
inherited UVs and the stretch gate remain fixed; the final audit measures actual
Float32 density and distortion. If no representable placement passes, the triangle
is retained and publication is refused. Native unwrap runs on
the editor thread; projection runs on a worker with cancellation support.

Reverse is an alternative to the forward run. With **Prepare with Transfer** on it makes
the islands itself, by the five stages of the forward run on copies; a run before it is
not needed, and the result of the last **Make Lightmap UVs** is taken again where it is
exactly what the preparation would make. With it off it takes the lightmap UVs made last
and groups them anew: every ticked LOD must have new ones, in one shared layout (**Atlas
per mesh** off). **Make Lightmap UVs** always runs the forward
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

## Forward against Reverse on three models

Status: the paired model comparison of 2026-10-12. Only the section Current describes the present solver; every Historical section is an earlier state of it.

### Current: whole-shell repair and full shared packing

Fresh full-chain evidence: `_results~/reverse-rebuild-20261012/models-4/`.
The default Reverse button internally prepares the ordinary Transfer chain on
working copies, retaining its configured junction cuts. Reverse then repairs bad
components as connected shells, projects whole islands coarse-to-fine and packs
all linked families on an empty atlas. It does not cut unmatched faces into new
triangles. Invalid repaired components become actual local-frame donors before
projection; overlap permission does not disable ordinary inheritance.

Unity 6000.2.6f2: all three models complete in both policies. All 16 Reverse LOD
reports have zero invalid/collapsed faces and unexpected overlaps. All 30 ordinary
Forward layouts match the published control byte-for-byte. Source mesh snapshots
and geometry match, except for authorized exact-zero-area cleanup on working copies.
A separate adjacency/similarity audit checks 319 Cafe, 1244 Kitchen and 4989 Kamaz
healthy islands per policy, maximum UV residual 1.59e-7. No geometric subdivision
is generated by Reverse (`splitSourceFaces = 0`).

LOD0, minimum 32 tex/m, 2 px padding, common final density filling enabled:

| Model | Ordinary bbox fill | Reverse exclusive | Reverse overlap | Reverse atlas side |
| --- | ---: | ---: | ---: | ---: |
| Cafe_Table_A_01 | 40.2% | 80.4% | 80.4% | 2048 |
| Modern_Kitchen_A | 39.4% | 62.5% | 62.4% | 1024 |
| Kamaz Typhoon | 57.5% | 74.8% | 74.9% | 4096 |

Overlap relationships remain on their geometric underlays: Kitchen LOD0 has 731
allowed pairs, Kamaz LOD0 417 and LOD1 174. Exclusive has none. Counts describe
triangle contacts, not the number of details. Both compile configurations pass;
447 EditMode tests passed, zero failed, 34 optional fixture skips.

Packing and correspondence remain distinct. Kitchen LOD1 UV alignment is 73.3-73.5%;
Kamaz LOD1 87.7-88.4%, LOD2 about 83.3%. Cafe LOD1 reaches 99.2%, while its coarsest
LOD remains at 45.8%. These results do not certify identical baked lighting on
every surface. The older rejected per-face repair reached 78.4% Kamaz overlap fill
at the cost of fragmenting defective components; this intact rebuild reaches 74.9%.
Repair can still add native parameterization seams to an already-invalid curved
component, while healthy island boundaries stay intact. Genuinely subtexel faces
use at most a 0.01 bake-texel shared-corner correction (0 / 53 / 10 faces per
Cafe / Kitchen / Kamaz chain); raw worst-stretch diagnostics remain visible.

Actual comparisons: `Cafe_Table_A_01-all-lods.png`, `Modern_Kitchen_A-all-lods.png`
and `kamaz_Off-all-lods.png` in the artifact root. Columns show ordinary Transfer,
exclusive Reverse and overlap Reverse. Independent numeric and geometry checks
are in `independent-audit.json`; full implementation details and rejected trials
are documented in [the experiment log](../EXPERIMENTS.md).

### Historical: required full repack with prepared or existing donor UV

Continuation from `6f3f66d0`, fresh artifacts:
`_results~/reverse-full-repack-20261011/models/paired/`.
The editor always requests complete shared-family packing after projection.
Coarsest-LOD preparation and optional common-scale filling are independent:
disabling either does not leave the seed fixed while only adding new charts.
Existing seed selection also accepts the current Transfer result, rather than
falling back to an unusable original UV2 when no Repack result exists.

Rectangle packing no longer adopts the entire intermediate placement as its
fallback or on a higher bbox cost. Its fallback performs complete triangle-mask
packing on an empty canvas. Optional compaction starts from a completed fresh
pack. If required final packing fails, no intermediate result is published;
the previous editor meshes remain owned and displayed.

Twelve real Reverse chains complete: each of Cafe_Table_A_01,
Modern_Kitchen_A and Kamaz Typhoon, both overlap policies, with preparation
inside Reverse or consumption of an existing normalized working seed. The
existing seed is prepared separately on detached copies before invoking the
unprepared path; these rows do not feed defective original UV2 into Reverse.
All 32 Reverse LOD quality reports have zero invalid/collapsed UV faces,
zero zero-area geometry faces and zero unexpected overlap pairs. All twelve
reports record completed shared-family packing without global seed, refinement
or final-packing refusal. Input hashes/transforms match the preceding comparison,
original mesh snapshots stay unchanged, and all 30 Forward layout JSON exports
match the preceding accepted baseline after parsing every field.

LOD0 bbox fill and P95 stretch with an existing donor UV, minimum density
32 tex/m and padding 2 pixels:

| Model | Exclusive fill / P95 stretch | Overlap fill / P95 stretch | Atlas side, exclusive / overlap |
|---|---:|---:|---:|
| Cafe_Table_A_01 | 49.5% / 1.000 | 55.3% / 1.000 | 128 / 128 |
| Modern_Kitchen_A | 60.2% / 1.002 | 62.4% / 1.002 | 512 / 512 |
| Kamaz Typhoon | 60.5% / 1.214 | 59.3% / 1.224 | 2048 / 2048 |

In the normal preparation mode, LOD0 fills remain 49.5/55.3% for Cafe,
60.6/63.1% for Kitchen and 59.5/57.8% for Kamaz, as measured below.
Existing-seed overlap records 38, 683 and 3,351 allowed LOD0 overlap pairs
respectively. Final common filling raises actual density to 38.7/41.4,
99.9/101.5 and 108.9/111.4 tex/m. These results do not establish better chart
stitching or optimal packing: Kamaz still has 4,880/4,390 packing families,
visible empty regions and higher P95 stretch than Forward.

The broad graphics-enabled Unity EditMode run passes 358 of 386 cases,
with zero failures and 28 optional-fixture skips. It covers actual donor motion
in all four preparation/filling combinations, inherited/overlay motion, six
completed-chain replays, empty-canvas ring nesting and refusal without
intermediate publication. After the last narrow working-donor selection and
footprint-status changes, the four editor publication controls and the fresh
rectangle-refusal control pass all five cases separately, with zero failures.
Both final FBX reference-compile
variants pass. The model benchmark also executes the additional existing-seed
comparison branches against all three actual FBX fixtures.

`*-prepared-vs-existing.png` in the artifact root compares actual LOD0 triangles
for Forward, prepared Reverse and existing-seed Reverse in both overlap modes.
The `*-all-lods.png` files retain every LOD for the normal preparation mode.

### Historical: stable charts, local cuts and shared family packing

Fresh final-source artifacts:
`_results~/reverse-cuts-pack-20261011/accepted-models/paired/`.
The baseline is `160d976a`; main `9ab555c9` was merged in `8459785`.
Both overlap policies complete on Cafe_Table_A_01, Modern_Kitchen_A and Kamaz
Typhoon. These are complete Unity pipeline runs from detached original meshes,
not additional packing replays. Input keys, stream hashes and transforms match
the authored-seed comparison below. All original input snapshots stay unchanged.

LOD0 measurements, minimum requested density 32 tex/m and padding 2 pixels:

| Model | Forward bbox fill / P95 stretch | Reverse exclusive bbox fill / P95 stretch | Reverse overlap bbox fill / P95 stretch | Reverse atlas side, exclusive / overlap |
|---|---:|---:|---:|---:|
| Cafe_Table_A_01 | 40.2% / 1.210 | 49.5% / 1.000 | 55.3% / 1.000 | 128 / 128 |
| Modern_Kitchen_A | 39.4% / 1.100 | 60.6% / 1.003 | 63.1% / 1.006 | 512 / 512 |
| Kamaz Typhoon | 57.5% / 1.064 | 59.5% / 1.219 | 57.8% / 1.224 | 2048 / 2048 |

All sixteen Reverse LOD quality reports have zero invalid or collapsed UV
faces, zero zero-area geometry faces, and zero unexpected overlap pairs.
LOD0 records 38 allowed overlap pairs for Cafe, 882 for Kitchen and 3,335 for
Kamaz in overlap mode. Exclusive mode records none. Seed packing, global seam
refinement and final packing have no refusal in these six chains. Optional
local cut protection can still retain a donor patch; zero global refusal does
not mean every possible junction was cut.

The defect was partly before packing: unsupported finer faces were unwrapped
again after each projection/cut attempt, changing the parameterization of a
shell. A full finer-input parameterization is now prepared once, then reused.
Explicit strip regions are not split a second time. Recreated face records
receive a rebuilt overlap graph, and repeated arbitration starts from the
projection layer rather than a stale previously assigned rank. Whole donor
patches and ancestors are protected locally when a cut cannot keep their
coverage; independent patches still retain their accepted cuts.

Final packing moves connected ancestry/overlay families with one quarter turn,
common scale and translation. It additionally tests higher common pixel
density in a larger canvas to reduce the relative cost of gutters between
thousands of small charts. The realized LOD0 densities are 38.7/41.4 tex/m for
Cafe, 100.2/102.5 for Kitchen and 109.0/109.6 for Kamaz. Therefore these fill
gains do not claim unchanged atlas size or exactly 32 tex/m. The optional native
family-envelope candidate did not win any of these six fresh comparisons;
the accepted layouts use the managed shared-family and footprint searches.

The full final graphics-enabled Unity EditMode run records 377 cases:
349 passed, zero failed and 28 optional-fixture skips. It includes all six
completed-chain packing replays, actual Float32 metric/contact checks and
ancestry/overlay rigid-motion checks. Both FBX reference-compile variants pass.
All thirty Forward mesh layout JSON exports match the earlier authored-seed
baseline after parsing every field. Kitchen's pre-existing 54 collapsed
Forward UV faces remain; this Reverse change does not fix ordinary Transfer.
The two Reverse findings in review `5484582384` are also addressed: compact
seed density propagates to finer allocation, and rejected underlay projections
cannot leave orphaned support flags.

The actual UV images are `Modern_Kitchen_A-all-lods.png`,
`kamaz_Off-all-lods.png` and `Cafe_Table_A_01-all-lods.png` in the artifact root;
the corresponding `*-lod0.png` files show all three transfer modes side by side.
These plots use exported triangles, not reconstructed packing rectangles.
Remaining limitations are visible: Kitchen still has 1,584/1,356 rigid packing
families and Kamaz 5,003/4,510. Kamaz retains many tiny charts, empty regions and
higher P95 stretch than Forward. This is a verified defect/packing improvement,
not a claim that Reverse quality or fragmentation is fully solved.

### Historical: authored-chart default seed

Baseline `81e9fb59`, fresh full-pipeline artifacts:
`_results~/source-seed-default-20261011/paired/`. Reverse starts from detached
original coarsest meshes, retaining UV0 chart domains, applying the ordinary
Repack ARAP metric repair, then seed normalization and local intrinsic rescue.
No prior forward Transfer is required. Unity seed charting is now opt-in.

All six Reverse chains complete at 32 tex/m and padding 2. All LOD quality
reports contain zero collapsed UV faces and unexpected overlap pairs; original
input snapshots remain unchanged. Thirty ordinary Forward mesh layout exports
are byte-identical to the preceding comparison. LOD0 measurements:

| Model | Exclusive bbox fill / P95 stretch | Overlap bbox fill / P95 stretch | Allowed overlap pairs |
|---|---:|---:|---:|
| Cafe_Table_A_01 | 52.7% / 1.000 | 55.4% / 1.000 | 38 |
| Modern_Kitchen_A | 36.4% / 1.072 | 40.5% / 1.055 | 683 |
| Kamaz Typhoon | 53.3% / 1.209 | 43.9% / 1.223 | 3531 |

This changes the seed policy, not a claim of uniformly improved packing.
Kitchen and Kamaz overlap retain the audited seed trial without optional
junction cuts after the cut chain introduces an unclassified contact. Cafe
overlap retains baseline donor faces after a contact refusal; both Kamaz modes
retain baseline donor faces where a seam trial loses inheritance. Final family
packing completes in all six modes. These refusals remain in the report and
never trigger Unity seed charting automatically. Finer unsupported surface
charting remains a separate path.

The final graphics-enabled EditMode run passes 331 cases with 34 optional skips
and zero failures. Both FBX reference-compile variants pass. A preliminary
no-graphics run had two lightmap texture-readback failures; both pass with the
graphics device active. Source seam/material/tangent/colour preservation and
the explicit Unity option are covered by new controls. Visuals show actual
last-LOD and LOD0 UV exports for ordinary Forward and both Reverse policies.

### Historical: connected families and independent packing searches

Latest fresh paired artifacts: `_results~/finalpack-20261011/regression/paired/`.
Baseline is `a51de228`; the older texel-policy captures below have identical
input hashes and transforms. All exported positions, indices, metric frames
and face correspondence records also match. This isolates the result to final
UV placement, rather than accepting a change of geometry or donor selection.

LOD0 bbox fill at 32 tex/m, padding 2:

| Model | Forward | Reverse exclusive before / after | Reverse overlap before / after |
|---|---:|---:|---:|
| Cafe_Table_A_01 | 40.2% | 59.5% / 59.5% | 61.5% / 61.5% |
| Modern_Kitchen_A | 39.4% | 40.9% / 40.9% | 45.6% / 45.6% |
| Kamaz Typhoon | 57.5% | 34.1% / 52.6% | 50.1% / 50.1% |

Kamaz exclusive at 10 tex/m improves from 10.0% to 38.9%; overlap stays at
40.4%. Atlas sizes do not change: Kamaz 512/1024, Cafe 64/128 and Kitchen 256
at 32 tex/m. All completed Reverse chains retain zero collapsed faces and
unexpected overlap pairs. Original mesh snapshots remain unchanged.

The old final pack treated a retained region label as a rigid family even
after its disconnected pieces had been placed separately. It reserved the
empty space between those pieces. Packing now starts with geometric/UV
corner-connected components and joins their recorded donor/overlay links.
Preliminary tightening no longer pre-exhausts every fresh footprint order.

The affected Unity run recorded 380 tests: 372 passed, 7 optional skips and
one fixture failure. The fixture marked faces inherited without recording
their parent LOD/face, relying on coincident chart numbers to join surfaces.
It now supplies explicit ancestry and additionally asserts one shared family;
the original UV, density, geometry and overlay assertions remain.
The final-source focused repeat passes 206 tests with zero failures and five
optional skips, including the corrected fixture and all six packing replays.
Both FBX reference-compilation variants pass. These are separate runs, not one
fresh all-green 380-test run.

Six separate completed-chain replays audit every recorded ancestry and ordered
overlay relation against one quarter-turn, scale and translation. The largest
motion error is below 0.00014 pixel. These replays start from already packed
outputs and can choose another atlas size/density; their additional fill gains
are not substituted for the fresh pipeline measurements above.

The nine-asset inherited-area regression gate retains its frozen thresholds
in both policies: eight assets complete, Kitchen retains its existing seed
refusal at the corpus density. The current fix does not resolve Kitchen's
packing, excess Kamaz fragmentation, ordinary Forward target defects or the
previous semantic overlap-coordinate witnesses described below.

### Historical continuation: source-local metrics and family compaction

Paired artifacts: `_results~/reverse-model-repair-20261011/texel-policy/paired/`.
These supersede the older paired2 measurements below. Both runs use the same
frozen inputs, settings and source-preservation checks. The comparison PNGs
contain every LOD, with Forward, Reverse exclusive and Reverse overlap columns.

LOD0 bbox fill at 32 tex/m:

| Model | Forward | Reverse exclusive | Reverse overlap |
|---|---:|---:|---:|
| Cafe_Table_A_01 | 40.2% | 59.5% | 61.5% |
| Modern_Kitchen_A | 39.4% | 40.9% | 45.6% |
| Kamaz Typhoon | 57.5% | 34.1% | 50.1% |

Kitchen Reverse now completes both policies at 32 tex/m with zero collapsed
faces and unexpected overlap pairs on both LODs. Its intermediate 11.5/11.6%
fills improved through validated family compaction; P95 stretch is 1.07 on
LOD0 and approximately 1.00 on LOD1. At 10 tex/m it still refuses a positive-area
seed face whose pixel altitude is about 1.43e-8. That face is preserved, and the
refusal remains visible rather than publishing an incomplete mesh.

Kamaz Reverse has zero collapsed faces and unexpected overlap pairs across all
three LODs. Exclusive fills are 34.1/41.2/43.0%; overlap fills are 50.1/49.9/44.3%.
LOD0 P95 stretch is 1.15/1.16, and maximum stretch remains below 4. However,
exclusive LOD0 packing is worse than paired2, and drops to 10.0% at 10 tex/m.
It has 5262 connected charts at 32 tex/m versus 2146 in Forward. Its optional
junction refinement still refuses a face that loses inheritance across a seam.
This is an unresolved fragmentation/correspondence defect, not a satisfactory
packing result. Overlap mode at 10 tex/m fills 40.4%.

Ordinary Forward is also unresolved: Kitchen LOD0 has 54 collapsed UV faces;
its LOD1 has 13 and 326 unexpected pairs. Kamaz LOD1 has 111 collapsed faces
and 594 unexpected pairs; LOD2 has 84 and 140 in the paired capture. Dense
Forward source packing cannot establish valid transferred targets.

The complete affected run recorded 637 tests: 632 passed, 4 skipped, one failed
on the Kamaz Forward pair-count cap. Exact comparison with the frozen input
showed the same overlap area (0.000226321486 versus 0.000226321546), while seam
subdivision increased 3786 faces to 4462 and 96 intersecting pairs to 152. The
regression gate now retains the frozen overlap-area baseline with 1% tolerance.
A separate control verifies that subdividing both intersecting faces increases
pair count while preserving their overlap-area sum. The subsequent focused
Forward/viewport/quality run passed 206 tests, skipped 8 optional tests, and
had no failures. Both FBX compilation variants passed. This is a full affected
run plus a focused repeat, not a claim of one fresh all-green 637-test run.

The nine-asset inherited-area gate passed in both overlap policies. Eight
assets completed; Kitchen at its corpus density retained its existing seed
refusal. DressingTable recovered to 87.97/87.98% inherited area, above the
unchanged frozen acceptance threshold. Increasing maximum atlas capacity no
longer rejects representable cuts in the actual working donor atlas. Original
mesh snapshots were preserved throughout.

Independent overlap-coordinate spot checks are also retained. Kitchen tests
500 of 520 marked faces with maximum error 0.079 texel. Cafe tests all 48, below
0.000007 texel. Kamaz at 32 tex/m tests 2009 of 2418 faces; twelve tested corners
exceed 0.25 texel, with maximum 0.831 texel. This audit uses each face's recorded
immediate donor triangle, so semantic donor selection and other corners remain
unproven. The witnesses must be traced before declaring overlay correspondence
correct for every detail.

Latest main `cd8d848d` (package 1.1.42) is integrated after those UV captures.
It adds shared FBX format/embedding settings. Import probes retain their source
policy, while internal polygon splitting still uses a Binary scratch document.
All four Binary/ASCII input/output combinations retain audited UV seams and
neighboring polygons. Same-format stored doubles remain exact; SDK Binary-to-ASCII
conversion is allowed one double spacing in the stored-channel test. The source
FBX and metadata byte-preservation checks remain exact. The post-merge FBX run
passes 217 tests with zero failures and one optional skip; both reference compile
variants also pass. It does not constitute a repeated UV-model capture.

### Historical paired2 baseline

This compares the ordinary LOD0-to-coarse workflow against progressive
coarse-to-LOD0 Reverse, including both projected-overlap policies. The result
does not establish that either workflow is ready for arbitrary models.

Baseline: `eccca7d1439c7701b5a03790a763f3b140896b1b`, plus the unpublished
underlay/strip/footprint changes in this worktree. These are dirty-worktree
results, not measurements of a published package revision.

### Method

`PreviewLodSwitchTests.FrozenForwardReverseComparison` uses private copies of
Cafe_Table_A_01, Modern_Kitchen_A and Kamaz Typhoon (`kamaz_Off.fbx`). Each model
is run at 10 and 32 tex/m, padding 2, border padding 0, shared atlas, rotation
and axis alignment enabled, narrow-junction cuts enabled. Forward uses adaptive
symmetry and the normal full pipeline. Reverse prepares its seed independently;
it never consumes the Forward output. Both start from the same frozen imported
mesh data and renderer transforms after precision-preserving input preparation.

Each capture records input hashes, transforms, requested settings, completion or
refusal, UV/geometry for every LOD and the same `LightmapUvQuality` measurement
used by the Viewer. Mesh snapshots are compared after all runs. All six paired
captures preserved their source meshes.

Packing fill is measured inside each layout's **own bbox**, not inside a forced
unit square. An intentionally shorter rectangular layout is not penalized for
the unused square outside its bbox. The native Forward pack dimensions include
internal oversampling; they are not compared as final bake resolutions. The
extra analysis reports normalized UV density without confusing these internal
pixels with the final lightmap resolution.

Unity 6000.2.6f2, DX11, separate disposable consumer project; the user's open
Unity projects and installed package were not updated. Local artifacts:
`_results~/forward-versus-reverse-20261011/paired2/`. The six capture tests passed
in 236 seconds. This means capture and source-preservation checks passed;
algorithmic refusals are recorded below, not converted into successful layouts.

### LOD0 packing at 32 tex/m

| Model | Ordinary Transfer | Reverse exclusive | Reverse overlap |
|---|---:|---:|---:|
| Cafe_Table_A_01 | 40.2% | 59.5% | 61.5% |
| Kamaz Typhoon | 57.5% | 46.4% | 49.4% |
| Modern_Kitchen_A | 39.4% | seed refused | seed refused |

Cafe has no collapsed UV faces or unexpected intersections in either direction.
Its area-weighted P95 anisotropy is 1.21 on Forward LOD0/1 and 2.10 on LOD2;
Reverse is approximately 1.00 on all three. Overlap mode records 38 allowed
triangle-intersection pairs on LOD0 and LOD1. The successful table result must
not stand in for the other models.

### Kamaz at 32 tex/m

| Mode | LOD | bbox fill | P95 anisotropy | collapsed UV faces | unexpected overlap pairs |
|---|---:|---:|---:|---:|---:|
| Forward | 0 | 57.5% | 1.06 | 0 | 0 |
| Forward | 1 | 56.4% | 1.10 | 114 | 594 |
| Forward | 2 | 46.0% | 1.21 | 87 | 95 |
| Reverse exclusive | 0 | 46.4% | 1.15 | 0 | 0 |
| Reverse exclusive | 1 | 45.8% | 1.14 | 0 | 0 |
| Reverse exclusive | 2 | 39.1% | 1.07 | 0 | 0 |
| Reverse overlap | 0 | 49.4% | 1.16 | 0 | 0 |
| Reverse overlap | 1 | 49.0% | 1.16 | 0 | 0 |
| Reverse overlap | 2 | 43.3% | 1.07 | 0 | 0 |

Reverse overlap additionally records 3779 allowed pairs on LOD0 and 1289 on
LOD1. P95 does not expose all thin-face failures: the Forward target also has
extremely stretched individual triangles. A dense source atlas is therefore
not evidence of a valid transferred atlas.

LOD0 has 2146 connected UV charts in Forward versus 4486/4617 in Reverse
exclusive/overlap. This count uses exact shared UV edges in the exported output;
it is different from a provenance family count. Reverse produces more small
independent regions and leaves a large empty block within its bbox. All four
Kamaz Reverse trials at 10/32 retain rectangle family packing:
`finalPackingFootprints=false`. Their optional seed preparation reports a
Float32 metric refusal; accepted donor seam cuts also disappear
(`splitSourceFaces=0`). Successful analytic letter-shape controls do not resolve
these actual model refusals.

At 10 tex/m, Kamaz LOD0 bbox fills are 24.1% Forward, 39.5% Reverse exclusive,
and 37.4% Reverse overlap. Consequently, no unconditional claim that Reverse
packs better or worse is supported: compare settings and the complete chain.

### Kitchen and remaining regression

Kitchen Reverse refuses seed preparation in all four runs, before publishing a
layout. Face 53 cannot preserve its UV metric at final Float32 placement,
including the audited fallback. Forward completes but is defective: at 32
tex/m it contains 54 collapsed LOD0 UV faces, and LOD1 has 12 collapsed faces
and 326 unexpected intersection pairs. At 10 tex/m these are 55, 4 and 251.

The separate 621-test affected-suite run had 616 passed, one failed and four
skipped. The failure is a real inherited-area regression on
Modern_DressingTable_A in both overlap policies. The unpublished Reverse rewrite
does not pass its frozen corpus acceptance gate.

### Overlay-coordinate spot audit

An additional independent calculation projects output corners onto their
recorded immediate donor triangle and compares its barycentric UV against the
exported UV. Only projections inside that donor triangle are included; a face
can legitimately use another triangle of the same chart. This is a spot audit,
not a complete proof of semantic underlay selection.

Cafe tests all 48 marked overlay faces, with maximum error below 0.000007 texel.
At 32 tex/m, Kamaz tests corners on 2013 of 2422 overlay faces. Seven tested
corners differ by more than 0.25 texel; the maximum is 0.653 texel. Witness mesh,
face, corner and donor coordinates are saved in
`comparison/overlay-coordinates.json`. These require tracing the actual selected
donor for each corner before concluding whether projection or the single-face
provenance record is responsible. Allowed overlap counts alone do not prove
that every detail was placed on the intended underlay.

### What the comparison identifies

1. Seed normalization, seam subdivision and new-chart allocation need to retain
   complete valid regions on real models. Unconditionally accepting the layout
   of a simple control is insufficient; Kamaz still rolls back its cuts, and
   Kitchen has no Reverse result.
2. A projected detail and its underlay need verified coordinate correspondence
   and one shared packing transform. A boolean allowed-overlap classification
   cannot substitute for that coordinate check.
3. Final family packing must use the actual occupied union. Its current optional
   footprint attempt is not accepted on Kamaz, so rectangular reservations keep
   the holes and gaps visible in the comparison.
4. Ordinary Forward needs separate target-face validation and repair. Its dense
   LOD0 packing hides substantial target collapse and overlap defects.

Regressions and refusals remain visible in the benchmark. The current rewrite
is not described as a completed Transfer fix.
