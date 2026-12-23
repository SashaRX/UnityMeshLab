# Local Cap: topology, geometry and Remesh integration

Status: finished research. What the package does now is in [CAP.md](CAP.md) and [BRIDGE.md](BRIDGE.md);
the offline steps that led there are [at the end](#offline-experiments-of-2026-10-09).

Research date: 2026-10-09. Repository baseline: `ba16d67`, PR #225,
`codex/remesh-and-bake`. This document proposes experiments; it does not add a
production Cap, a dependency, or a native change. Conclusions about our models
below come from the recorded captures, not from running the cited libraries.

The subsequent [architecture and implementation plan](CAP.md#the-plan-of-2026-10-09-working-model-data-boundaries-controls) maps
these ideas onto the actual code and records the known-box structure probe.

## Decision

Use a per-opening pipeline: **extract the actual source boundary, classify its
surface domain, construct a constrained local patch, and validate the assembled
mesh**. A triangulator is one part of this pipeline. Filling every boundary
cycle independently, or projecting everything onto a world-space floor, is not
a general repair algorithm.

Keep three operations explicit:

- **Cap-only:** preserve all original positions, faces and attributes; add faces
  and optionally interior vertices.
- **Local repair:** replace a bounded source collar when its connectivity or
  geometry prevents Cap-only closure. Preserve its outer interface and report
  every changed original face and displacement.
- **Reconstruction:** replace a larger surface when local constraints cannot
  be satisfied. This has a different shape-preservation contract.

An open boundary does not say whether the missing surface should be restored.
A cup mouth, a deliberately open sheet, and an accidental missing face can have
similar boundary graphs. Automatic closure needs a stated intent, a size policy,
or a selected opening. A thick-walled vessel can have a closed manifold surface
while its cavity remains open to the air: its inner and outer walls meet at the
rim. A handle tunnel is likewise not necessarily a boundary hole.

## What published algorithms establish

| Source | Relevant result | Limit for our use |
| --- | --- | --- |
| [CGAL 6.2.1 hole filling](https://doc.cgal.org/latest/PMP_Mesh_repair/group__PMP__hole__filling__grp.html) | Near-planar boundaries can use a fitted plane and constrained 2D Delaunay; fallback searches 3D Delaunay facets and optionally a wider cubic search. Preconditions differ by method. | Successful triangulation is not a solid certificate. Use explicit budgets rather than allowing unbounded expensive fallback. |
| [CGAL repair manual / Liepa-based pipeline](https://doc.cgal.org/latest/PMP_Mesh_repair/index.html) | Triangulate, refine, then fair. Patch selection prioritizes the worst dihedral angle, with area as a tiebreaker. Complex boundaries can still produce self-intersections. The manual also distinguishes combinatorial vertex splitting from geometric manifoldness. | We need independent intersection and geometric vertex-link checks. Duplicating coincident vertex indices cannot satisfy our position-welded contract. |
| [PMP `fill_hole`](https://www.pmp-library.org/group__algorithms.html) | Angle/area triangulation followed by remeshing and curvature fairing; intended for simple holes with manifold boundary vertices. | Not a general solution to branching or intersecting boundaries. |
| [Zou, Ju, Carr, 2013](https://www.cs.wustl.edu/~taoju/research/triangulate_final.pdf) | Extends dynamic programming to multiple non-planar polygons, including holes with islands; optimizes additive triangle/adjacency costs and enforces manifold triangulation. Its definition permits geometric self-intersection. | Useful for compound 3D domains, but geometric acceptance remains separate. Optimal means optimal for the specified cost/candidate set, not recovered original shape. |
| [Yip, Stahl, Schellewald](https://arxiv.org/abs/2311.12466), [reference implementation](https://github.com/Mauhing/hole-detection-on-triangle-mesh) | Boundary detection handles singular vertices in edge-manifold triangle meshes. | Detecting a boundary is different from constructing an embedded, manifold filling. Do not extend the premise to edges with more than two incident faces. |
| [MeshLib fill/stitch API](https://meshlib.io/documentation/Cpp/group__FillHoleGroup.html), [parameters](https://meshlib.io/documentation/Cpp/structMR_1_1FillHoleParams.html) | Separates filling from bridging two holes; exposes fill plans, metrics and a new-face mask. Parameters include stopping before bad triangulation. | Some paths fall back to a centroid fan; other options can create a degenerate band. Neither is suitable as an unchecked fallback under our strict guards. |

These are algorithm references and potential offline comparators, not an approved
Unity dependency selection. Any library integration needs a separate build,
distribution and license review. The 2013 author-hosted paper was available to
the search index; direct full-file retrieval timed out during this research.

## Evidence from our benchmark

The [independent contour experiment](#pileofbricks-topology-against-geometric-intersections) produced a
topologically clean candidate that nevertheless added **46 crossing/overlap
pairs and 20 nonadjacent contact pairs**. These are face pairs, not counts of
independent defects. The large projected boundary contained other contours;
independent full lids occupied the same surface domain.

The [compound experiment](#pileofbricks-the-compound-cap) eliminated new geometric
intersections using interior refinement, but retained one disconnected vertex
fan. It also used an explicit world-space floor: an experimental shape choice,
not local continuation of the missing surface.

The [branch reconnection](#pileofbricks-cap-branch-reconnection) removed that fan without moving
source vertices or creating new intersections. Yet **four original source
crossings remained**. At resolution 128, raw native output still had **20
duplicate faces / 47 non-manifold edges** with Solve off, and **21 / 48** with
Solve on. Thus the Cap was accepted locally, but the source was not certified
as a solid. Those measurements do not establish that Cap causes or fixes the
remaining native defects.

## Proposed extraction and classification

1. Preserve the source arrays and a face-provenance map. Build a geometry-only
   connectivity view with the same exact position equality as `RemeshTopology`.
   Attribute seams are not holes. Do not merge nearby sheets by a global epsilon.
2. Enumerate directed boundary halfedges from edge incidence. Record the
   adjacent source triangle, its opposite vertex, component and face-fan identity
   at each endpoint. In an ordinary manifold boundary, traverse through the
   incident face fan to the next boundary edge. Do not choose the next edge
   merely by vertex ID, proximity or projected turning angle.
3. Preserve separate corner/fan occurrences at singular geometric vertices for
   diagnosis and traversal. This bookkeeping is not a repair: acceptance must
   still inspect the final geometry after position welding. The frozen cycles
   in our branch case joined endpoints across the wrong source fans.
4. Analyze a small source collar around each opening: local edge lengths,
   boundary diameter, fitted-plane residual, face orientation, feature edges,
   nearby sheets and existing intersections. Edge-non-manifold and inconsistent
   winding configurations require explicit repair or refusal.
5. Group loops only when they belong to the same intended missing surface.
   Projected containment or opposite winding alone cannot establish that two
   3D boundaries form one domain. Once a planar compound domain is established,
   build its containment hierarchy, including islands and deeper nesting.

## Construction choices

| Opening | Proposed local construction | Acceptance concern |
| --- | --- | --- |
| Simple, nearly planar rim | Fit a local plane; verify its projected polygon is simple; constrained Delaunay inside that domain. Keep original 3D boundary coordinates. | A small plane residual does not rule out projected crossings, folds or collisions. |
| One rim crossing several planar faces | Segment contiguous boundary chains by plane support; reconstruct compatible plane-intersection feature edges; triangulate each resulting planar patch separately. | A single plane or smooth patch can remove the original corner; plane fitting alone does not establish missing-edge connectivity. |
| Warped rim | Boundary-aware 3D triangulation using angle/area costs; adjacent source triangles inform continuity. Refine inside the patch if needed. | Individually admissible triangles may collide with each other; complete candidate checks and bounded alternative search are required. |
| Narrow crack or two compatible borders | Stitch the appropriate sides, preserving ordering and orientation. Identical duplicate seams can be joined without inventing a lid. | Similar distance alone is insufficient to identify matching surfaces. Boundary resampling requires coordinated source-edge edits. |
| Outer rim with interior boundaries | One compound patch retaining those boundaries; planar constrained triangulation when justified, multiple-3D-polygon method otherwise. | Filling each rim independently overlaps islands; domain membership and vertex links must remain valid in 3D. |
| Touching or pinched boundary | Diagnose source fans; test a bounded Cap connection, or explicitly retriangulate a local source collar. | Index duplication or epsilon displacement must not disguise disconnected geometric fans. |
| Intentional opening | Preserve it, or create a separately selected Remesh proxy closure. | The shape and bake behavior of a lid cannot be inferred uniquely from the rim. |

Refinement should target local source sampling and Remesh cell scale without
introducing needless tiny triangles. Triangle shape quality helps downstream
decimation, but does not prove the missing surface's shape is correct. Fair only
new interior vertices with a fixed border initially; preserve sharp features.
Reject or shorten any smoothing step that introduces intersection, inversion,
or violates the chosen local shape prior.

There is no original triangle surface inside a genuine hole. Therefore distance
to the original mesh cannot certify the restored interior shape: it can instead
pull a valid lid towards the rim. Use a declared plane/continuation/user hint,
report patch excursion against that prior, and expose ambiguous cases.

## Whole-contour and partial-contour plane detection

The user's adjacent-missing-box-faces example requires a piecewise-planar
hypothesis. One closed six-edge boundary contains two consecutive three-edge
chains in different planes. Their missing common edge must be reconstructed
before independently triangulating the two faces. A single arbitrary
triangulation followed by fairing need not preserve that corner.

Proposed bounded classifier, after source-fan-aware boundary extraction:

1. Fit a plane to the entire cyclic contour. Account for boundary arc length so
   subdivision density does not dominate the fit. Require non-collinear support
   and check maximum endpoint distance, not only average/RMS residual. Collinear
   chains do not determine a unique plane. For straight mesh edges, endpoint
   distances suffice to bound distance along the segment.
2. If the whole contour passes the geometric tolerance and simple-projection
   checks, retain the single-plane candidate. Report the tolerance and residual;
   do not force original boundary positions onto the fitted plane.
3. Otherwise generate plane candidates from contiguous non-collinear chains and
   grow their support along the cyclic boundary, including across its start/end
   seam. Refit and verify the entire proposed chain at each extension; a series
   of locally small turns must not accumulate into an accepted curved chain.
4. Compare bounded alternative segmentations. Favor adequate support and fewer
   planes subject to residual limits; merge adjacent compatible candidates.
   Individual edges or arbitrary three-point fits are insufficient evidence of
   a separate face. Inspect source feature directions and collar geometry, but
   do not require adjacent source-face normals to equal the missing-face normal:
   a box's surviving side faces meet the missing face at a sharp angle.
5. Construct intersection-line candidates for compatible neighboring planes.
   An infinite line is not yet a valid missing edge: verify its finite endpoints,
   correspondence to chain junctions, face closure, winding and consistency with
   the surrounding mesh. Reject ill-conditioned near-parallel intersections or
   ambiguous connectivity. Do not infer right angles for arbitrary models.
6. Triangulate the resulting domains independently with shared reconstructed
   edges as fixed constraints. Preserve those features during refinement and
   fairing; apply the complete topology/intersection contract to their union.
   Failed piecewise-planar candidates may enter the bounded 3D-patch search or
   be refused with the reason recorded.

Plane-fit tolerance is a geometric classification parameter, not a welding
tolerance. Report it in mesh units and relative to local edge lengths, opening
diameter and native cell size. Account for coordinate precision and nearby-sheet
separation; do not use a voxel-scale threshold that silently merges thin layers.
Numerical equality predicates and permitted shape approximation stay separate.

Required analytic case: a box with two adjacent faces removed. The expected
candidate restores two planar quads, four triangles and their shared sharp
edge, without moving or adding boundary vertices. Test rotations, scales,
uneven edge subdivisions and contour start offsets. A box with opposite faces
removed instead has two separate planar boundary loops. Include a three-face
opening and a curved rim as controls for over-segmentation and ambiguity.

This is a proposed classifier and fixture contract, not a measured implementation
result. Geometry alone does not uniquely determine every missing surface.

## Acceptance contract

Apply all checks to the complete assembled candidate, including its final
float32 representation used by Unity/native code:

- Every preserved source face retains its positions, indices and attributes
  under Cap-only operation. Each selected boundary edge gains exactly one
  oppositely directed incident patch face; unselected boundaries are unchanged.
- Interior patch edges have two opposite incidences. No duplicate, degenerate,
  non-finite or inconsistently wound faces are introduced.
- Each geometric vertex has one connected manifold face link: a path on an
  open boundary, a cycle in the interior. Merely checking edge incidence misses
  bow-tie vertices.
- Verify the intended patch topology and boundary coverage. A connected disk
  has Euler characteristic 1; an annulus has 0. More generally, a genus-zero
  patch with b boundary components has characteristic 2-b. These values do not
  replace connectivity/link checks. Joining source components requires an
  explicitly intended topology change.
- Query an AABB/BVH against **all** source faces and previously accepted Caps,
  not only the collar. Check patch self-intersections as well. Shared features
  permit only their expected contact; adjacent faces may overlap beyond them.
- Audit original intersections separately from new ones. A local Cap can pass
  while global solid readiness fails. Repairing the original crossing is a
  separate source-edit operation.
- Re-run topology and geometry checks after smoothing and float conversion.
  Maintain separate budgets for shape error and numerical robustness; do not
  substitute an arbitrary weld tolerance for exact incidence.

Use transactional candidates: failed attempts leave the source unchanged, with
a specific reason and captured offending faces. Bound candidate search,
refinement, memory and execution time, and honor cancellation.

## Integration into our stages

The current `RemeshPipeline` passes `node.source` both into voxelization and into
Trim; `RemeshSurfaceRefine` builds its fit BVH from that source. Material/bake
projection also uses `node.source`. Production currently has no Cap stage.

For a future proxy-only Cap, preserve two references:

- `bakeSource`: original faces, UV/material/tangent data and donor policy.
- `remeshSupport`: original geometry plus accepted Cap, with synthetic-face
  provenance. Voxelization, Trim and geometric fitting must have an explicit
  policy for using this closure.

Adding Cap solely at voxelization while keeping later Trim/fit tied to the open
source is an integration risk; it has not been reproduced as a Cap regression
yet. Synthetic faces must not silently become UV/material projection donors.
The new surface needs an explicit bake policy: legitimate neighboring sampling,
a designated cap material, or an unresolved projection diagnostic.

Keep native output guards. Clean input is a prerequisite for interpreting a
native failure, not a guarantee that voxelization/Solve preserves manifoldness.

## First implementation experiment

Start offline with **source-fan-aware boundary extraction and simple planar local
Caps**, reusing the existing exact intersection and topology auditors. Keep the
boundary fixed, refuse ambiguous domains, and record each failure class. Next
add contiguous partial-plane detection and the adjacent-missing-box-faces case
above. Leave 3D compound filling and local source-collar edits as subsequent
experiments.

Analytic fixtures should include a concave planar rim, a warped rim, annular and
nested domains, a narrow crack, touching loops, a bow-tie vertex, thin nearby
sheets, reversed winding, preexisting intersections and collisions between two
Caps. Repeat representative fixtures under rotation, translation, scale and
float32 conversion. Include an intentional cup mouth and a closed thick rim.

For each candidate record source preservation, changed boundary coverage,
connected components, vertex links, new/existing intersections, minimum area,
triangle quality, patch excursion and deterministic refusal reason. Use known
analytic surfaces to measure reconstruction error; private models lack ground
truth for a missing face.

Then replay the private failures and native resolutions 64/128/256 with Solve
off/on, checking raw output, Trim and Simplify independently. Comparators should
use the same source, opening selection and budgets. A refusal is an explicit
outcome, not a reason to lower topology guards. No production automatic Cap
default should follow from this research alone.

## MeshLab Close Holes code audit — 2026-10-10

This follow-up inspects upstream source against our `df08572` baseline. It does
not run MeshLab on private captures or change our production Cap defaults.
MeshLab `main` was pinned to
[`71e7b0b`](https://github.com/cnr-isti-vclab/meshlab/tree/71e7b0b53cd98f520f84cb17b31bac6f1ef947cc);
its `src/vcglib` gitlink points to
[`c94ef4e`](https://github.com/cnr-isti-vclab/vcglib/tree/c94ef4e12e9ea3ae986d9af91005be8328d13719).
The normal filter and the legacy interactive editor are different paths.

### Normal Close Holes filter

[Filter dispatch](https://github.com/cnr-isti-vclab/meshlab/blob/71e7b0b53cd98f520f84cb17b31bac6f1ef947cc/src/meshlabplugins/filter_meshing/meshfilter.cpp#L1483-L1514)
requires edge manifoldness, then calls VCGlib ear filling. There is no automatic
vertex weld in this dispatch. The
[options](https://github.com/cnr-isti-vclab/meshlab/blob/71e7b0b53cd98f520f84cb17b31bac6f1ef947cc/src/meshlabplugins/filter_meshing/meshfilter.cpp#L514-L522)
include a boundary-edge-count limit (default 30), selected-boundary faces,
selection of new faces, intersection prevention (default on), and optional
patch refinement (default off). Edge count is not a physical hole-size measure.

[VCGlib ears](https://github.com/cnr-isti-vclab/vcglib/blob/c94ef4e12e9ea3ae986d9af91005be8328d13719/vcg/complex/algorithms/hole.h#L285-L603)
operate directly on 3D rim vertices. A priority queue prefers convex ears, good
triangle shape and smaller dihedral changes against adjacent faces. Accepted
triangles update neighbouring candidates. Intersection checks cover the rim's
incident face fans plus accepted triangles, rather than the whole connected
element. If the queue stalls, accepted ears remain. The returned hole count is
incremented before filling, so it counts attempts, not audited complete closures.

The same header has a separate
[dynamic-programming triangulation](https://github.com/cnr-isti-vclab/vcglib/blob/c94ef4e12e9ea3ae986d9af91005be8328d13719/vcg/complex/algorithms/hole.h#L655-L901)
using angle and area costs. It is not invoked by this filter; it should not be
described as the normal MeshLab Close Holes algorithm. Neither path explicitly
reconstructs missing planar feature edges or chooses Cap versus Bridge.

### Refinement is a separate construction stage

[Refine Filled Hole](https://github.com/cnr-isti-vclab/meshlab/blob/71e7b0b53cd98f520f84cb17b31bac6f1ef947cc/src/meshlabplugins/filter_meshing/meshfilter.cpp#L1516-L1549)
enables selected-face isotropic remeshing: split, collapse, flip and smooth.
It runs three cycles of coarse (3L), fine (L/3), and target (L) sampling, with
5/3/2 iterations respectively. Projection and source-distance checks are off;
the default L comes from 3% of the whole mesh bounding-box diagonal.

The
[smoothing selection](https://github.com/cnr-isti-vclab/vcglib/blob/c94ef4e12e9ea3ae986d9af91005be8328d13719/vcg/complex/algorithms/isotropic_remeshing.h#L1320-L1356)
keeps the selected patch interface fixed for Laplacian relaxation. However,
[`cleanFlag` defaults to true](https://github.com/cnr-isti-vclab/vcglib/blob/c94ef4e12e9ea3ae986d9af91005be8328d13719/vcg/complex/algorithms/isotropic_remeshing.h#L88-L97),
and the initial
[cleanup](https://github.com/cnr-isti-vclab/vcglib/blob/c94ef4e12e9ea3ae986d9af91005be8328d13719/vcg/complex/algorithms/isotropic_remeshing.h#L251-L295)
removes duplicate faces/unreferenced vertices and compacts the whole mesh.
This is not our original-face-prefix preservation contract. Refinement ideas
are reusable; the whole mutation path is not a drop-in Cap-only operation.

### Legacy Bridge editor

Under `unsupported/plugins_unsupported/edit_hole`,
[`FgtBridge`](https://github.com/cnr-isti-vclab/meshlab/blob/71e7b0b53cd98f520f84cb17b31bac6f1ef947cc/unsupported/plugins_unsupported/edit_hole/fgtBridge.h#L100-L134)
joins two boundary edges with two triangles. It can merge two loops into one
remaining loop, or split one loop into two. This is a seed connection followed
by filling, not an entire resampled strip generated in one operation.

[Automatic multi-bridging](https://github.com/cnr-isti-vclab/meshlab/blob/71e7b0b53cd98f520f84cb17b31bac6f1ef947cc/unsupported/plugins_unsupported/edit_hole/fgtBridge.h#L478-L580)
searches selected loop pairs and updates the hole list after each connection.
The
[two diagonal choices](https://github.com/cnr-isti-vclab/meshlab/blob/71e7b0b53cd98f520f84cb17b31bac6f1ef947cc/unsupported/plugins_unsupported/edit_hole/fgtBridge.h#L685-L754)
are scored by triangle quality after mesh-contact tests. The
[contact query](https://github.com/cnr-isti-vclab/meshlab/blob/71e7b0b53cd98f520f84cb17b31bac6f1ef947cc/unsupported/plugins_unsupported/edit_hole/fgtHole.h#L502-L521)
uses a spatial grid and face bounding boxes. This legacy code is useful as a
construction reference, but does not establish that two selected openings
belong to one missing surface. It also has no equivalent of our element-owner
exception for unrelated source geometry.

### Consequences for our next experiments

Our current planar path already has exact projected ear tests and constrained
Delaunay diagonal improvement (`RemeshPlanarCap.Triangulate`). Replacing it with
greedy 3D ears would not establish an improvement. The useful additions are:

1. A bounded 3D candidate for genuinely warped, simple rims that have no accepted
   planar-feature hypothesis. Preserve fixed rim positions and source winding;
   use shape quality and donor-collar normals for ranking, not for acceptance.
2. A seed-Bridge comparator after domain pairing has been accepted: insert a
   small connection, re-extract the remaining boundary, then fill it. Keep the
   complete-strip method as a separate candidate. Do not pair holes solely by
   distance or triangle quality.
3. Optional patch-only refinement, with a length policy based on the local rim
   and voxel scale, fixed original/feature vertices, and persistent synthetic
   face provenance. Audit after every geometry-changing stage.

Every candidate must retain our atomic acceptance per opening/domain, complete
position-welded topology checks, contact checks against the affected connected
element and other candidate faces, cancellation and work budgets. Contacts with
other elements remain non-blocking. Count actual remaining boundaries; a partial
ear fill must not be reported as a closed hole. A refused opening must not undo
independent accepted openings.

| Comparison case | Required result |
| --- | --- |
| Concave planar rim | Fixed boundary; no overlap; compare triangle quality with current Delaunay output. |
| Known warped smooth rim | Compare construction error and worst dihedral; prohibit collision and inversion. |
| Box missing two/three adjacent faces | Retain expected planes and shared feature edges; smooth filling is not equivalent. |
| Torus with a removed band | Compare complete-strip and seed-Bridge closure; preserve the intended tunnel. |
| Two unrelated open components | No automatic pairing; contacts with the other element cannot refuse a valid local Cap. |
| Valid and obstructed rims together | Keep the valid closure and preview the refused rim with its reason. |

Record preservation, synthetic-face masks, residual boundaries, vertex links,
new/preexisting contacts, triangle quality, patch excursion, work and refusal
reasons. Only then replay private captures and native 64/128/256 with Solve
off/on; local closure success alone is not native Remesh or bake validation.

## Near-planar source rims: relaxed tolerance (2026-10-10)

The private `Univer_SmallPorch_1` capture has 96 source vertices and 60 triangles.
Exact position welding leaves 35 vertices and one eight-edge boundary. Its
underside is planar, but the midpoint on the other missing face is offset by
`0.0009227395` source-local units (about 0.02% of that arc's span). The exact box
fixture did not exercise this authored bow: the old `1e-5` relative allowance
rejected the real staircase's second patch.

Cap revision 10 changes the relative plane-fit allowance to 0.1% of local
support span and the default minimum tolerance to `0.01` source-local units,
as requested. The effective bound is the larger of the two. Saved settings
with the former shipped `0.00001` default migrate to `0.01`; a missing loop
selection migrates to `all`. Other explicitly saved values, including zero,
remain intact.

This changes plane classification and the 2D triangulation projection only.
Source positions, indices, donors and FBX files are preserved. Continuous arcs,
unique decomposition, boundary conservation, vertex links, exact contacts
within the affected element, cancellation and search budgets remain checked.
Prepared snapshots include the Cap revision, so old refused preparations are
invalidated after the package update.

Regression coverage adds a bowed, subdivided box with two adjacent missing
faces, rotation, translation, scale and reversed winding. The private porch
replay checks both the new minimum and the relative allowance with a saved
`1e-5` minimum, then runs native Remesh at 64, Trim, Simplify and Unwrap with
Solve off/on. Both closures add six faces in two patches, leave no open edges,
and preserve every original source corner. Explicit `0.01` intersection tests
still refuse obstructed closures. `FairStall_Steps` also passes Cap and native
Remesh with the new default; `Garbage_Chute_Long` additionally passes Trim,
Simplify and Unwrap. These replays do not constitute a material-bake verification.

Local validation: 337 EditMode tests passed, no failures; 18 tests requiring
other private inputs or external prerequisites were ignored. Both C# compile
variants (FBX exporter defined/undefined) passed. The independent Python Cap
geometry benchmark passed all 115 tests.

## Curved source rims: explicit Surface Caps (2026-10-10)

The private `Univer_Column_C` capture has 2943 source vertices and 2142 faces.
Exact position welding leaves 1181 vertices and ten boundary loops with 13 to
24 edges. Four ornamental contours depart from their best-fit plane by about
0.10 source-local units. These are curved rims, rather than nearly planar box
faces. Replaying the captured `0.1` tolerance reproduces four refused loops;
the requested `0.01` minimum leaves seven refused loops. Increasing the planar
tolerance does not establish a unique missing feature surface.

Cap revision 11 adds an explicit `Surface Caps` closure mode. It appends to the
serialized enum without renumbering the existing Caps, Bridge or Automatic
values. Planar/local Cap and automatic collar pairing retain their behavior.
Surface Caps fills each selected rim as a disk by searching 3D ears, with fixed
rim vertices and source winding. Triangle shape and continuity with adjacent
donor/accepted Cap normals rank candidates. They cannot bypass acceptance:
every ear and the complete patch pass welded topology, remaining-boundary
conservation and exact contact audits within the affected element. Contacts
with other elements remain non-blocking. A curved disk is an explicit closure
choice; it does not infer that two torus rims should be independently capped.

The search accepts rims of 3 to 64 edges and has a 4096-candidate limit plus
the existing exact-contact work limit and cancellation. Backtracking keeps
candidate faces and contact statistics private. Refusal exports no partial
ears, preserves source donors and retains independent successful closures.
Accepted disks keep separate synthetic patch IDs for the existing Cap/Bridge
preview and projected removal masks. Prepared snapshots include revision 11.

The column closes all ten contours with 180 added triangles, zero refusals and
zero remaining boundary edges. Original source arrays and every source corner
are preserved. Native Remesh at 64 produces 5344 triangles. Trim removes zero
faces; Simplify produces 86 triangles with Solve off and 88 with Solve on.
Both results are closed and topologically valid. Final UV has three/four charts
respectively, no overlap pairs, no degenerate faces and no out-of-bounds UVs.
Mean/max UV stretch is 1.05538/1.66253 off and 1.01886/1.22499 on. This verifies
closure through native UV, not material baking.

Public regression fixtures cover a warped 20-edge prism under transforms,
scale and reversed winding; deterministic output; unchanged source prefix and
synthetic masks; cancellation and candidate limits; contacts with another
element; and preserving a valid closure beside a refused oversized rim. The
private column replay also freezes the two planar-tolerance refusal baselines.

Local validation: 350 EditMode tests passed, zero failures; 18 unrelated private
input/external prerequisite tests were ignored. Both C# compile variants passed;
the independent Python Cap benchmark passed all 115 tests.

## Real-library follow-up

The 2026-10-10 comparison runs MeshLab/MeshLib and our actual C# methods on nine
captured meshes, including plane preservation and downstream native replay.
See [CAP_FILL_COMPARISON.md](CAP_FILL_COMPARISON.md). It distinguishes
closure failures, geometrically valid but wrong-shape disks, and voxel failures
that persist across different Cap triangulations.

## Offline experiments of 2026-10-09

In the order they were made; all of them run from `Tools~/RemeshCapBenchmark`. Test counts are those of each step.

### P1: source-fan-aware boundary extraction

Status: finished offline step of 2026-10-09, since carried into managed code.

2026-10-09, continuing the [architecture plan](CAP.md#the-plan-of-2026-10-09-working-model-data-boundaries-controls).
Implemented in `Tools~/RemeshCapBenchmark/boundaries.py`. This is an offline
analysis stage: it adds no Cap triangles and changes no Unity/native code, model
assets or original position/index arrays.

#### Contract and traversal

The input is finite float32/float64 positions and integer triangle indices.
The analysis view welds exactly coincident positions independently of attribute
seams. It retains each original face/corner and vertex-index occurrence; nearby
sheets are never joined through a tolerance.

Halfedge identity is `face*3+corner`, directed with the source triangle winding.
Interior edges must have exactly two opposing incidents. Duplicate/degenerate
faces, non-manifold edges and inconsistent winding produce a refusal with
witnesses, rather than partially usable loops. Singular **vertices** are instead
retained as separate source face fans for diagnosis.

For a boundary halfedge `h=(a,b)`, begin at `next(h)` in its source triangle.
If that edge is interior, cross its twin and take `next(twin)`; repeat around
the incident fan at `b` until reaching another boundary edge. Verify matching
geometric endpoint and source-fan identity. The resulting successor map must
be a permutation of all directed boundary occurrences. Decompose it into closed
cycles, visiting each occurrence once.

This pairs boundaries by source surface connectivity, not by vertex IDs,
projected angle, spatial proximity or an arbitrary geometric graph walk.
A cycle may visit the same geometric position through different fans. Such a
cycle is not automatically a simple polygon; `requiresJunctionResolution=true`
records the singular positions it touches. Closed singular sources also retain
their fan diagnostics even when they have no boundary.

The extractor does not test source self-intersections, component volume or
missing-face shape. `extractionAccepted=true` means directed boundary extraction
passed, not that the source or a future Cap is an accepted solid.

#### Snapshot identity, selection and coverage

Each report has a SHA-256 identity over source array shapes, dtypes and values,
normalized to little-endian C-order bytes. Each loop identity incorporates that
snapshot and its directed halfedge sequence, starting at the minimum halfedge.
Repeated analysis of the same snapshot is deterministic, independent of array
memory layout. Changing source geometry, vertex/face indexing or orientation
creates a different snapshot; selections must not be reused across it.

`select_domains` supports all loops, a subset, or an explicitly empty selection.
It returns selected and unselected halfedge sets and junction diagnostics.
`validate_coverage` requires every selected directed occurrence exactly once,
preserves the unselected complement, and rejects duplicates, missing/extraneous
occurrences and stale snapshot/loop IDs. These are source-boundary checks;
opposing Cap-face orientation remains a later candidate audit.

The halfedge budget is checked before snapshot hashing and geometric traversal.
Early budget/cancellation refusal has a null snapshot hash. The budget bounds
triangle-corner count and fan-rotation work, not the byte size of an arbitrary
input vertex buffer. Cancellation checks occur between processing blocks and
cycle steps; NumPy bulk operations themselves are not interruptible. Refusal
never publishes a partial loop list.

#### Private PileOfBricks replay

The exact existing `_results~/pile-remesh-20261009/source.bin` capture has
4,709 source faces and 255 boundary edges. Automatic extraction produces
**7 cycles**, with lengths **203, 10, 19, 6, 3, 10, 4**. Two geometric positions
have disconnected source fans; both occur on the 203-edge cycle.

At welded slot 1228, the new source-following turns are:

- `1327 -> 1228 -> 1207`, source fan 1399.
- `1133 -> 1228 -> 1298`, source fan 262.

The previous frozen nine-cycle decomposition instead paired
`1133 -> 1228 -> 1207` and `1327 -> 1228 -> 1298`, as recorded in
[the branch experiment](#pileofbricks-cap-branch-reconnection). Those cross-fan turns explain
why vertex-only contour decomposition was insufficient as a source boundary
contract. The different cycle count is expected when these junctions are paired
through the actual source fans.

This replay is not a new triangulation/Remesh result. The large automatic cycle
requires explicit junction/domain analysis and cannot be passed directly into
`compound.py`, whose current input contract requires simple cycles. The four
previously measured original crossings have not been repaired or re-audited
by this extractor. The old compound and branch experiments remain comparison
baselines; their manually chosen contours are not silently replaced.

Private report: `_results~/cap-structure-20261009/pile-boundaries.json`.
No source capture or private geometry report is committed.

#### Reproduction and tests

```powershell
python 'Tools~/RemeshCapBenchmark/boundaries.py' --source SOURCE.bin --output PRIVATE_BOUNDARY_REPORT.json
# Repeat with snapshot-bound loop IDs from that report to select openings:
python 'Tools~/RemeshCapBenchmark/boundaries.py' --source SOURCE.bin --select LOOP_ID --output PRIVATE_SELECTION_REPORT.json
python -m unittest discover -s 'Tools~/RemeshCapBenchmark' -v
```

CLI exit 0 means extraction succeeded, including diagnosed singular vertices;
exit 2 means extraction was refused. Invalid input/selection raises an explicit
error. Output is JSON analysis only. The box structure probe now uses this
extractor rather than its previous ordinary-vertex loop walker.

**52/52 offline tests pass** with NumPy 2.1.3 and the existing pinned Triangle
20250106 dependency for compound tests. Fifteen new boundary test methods cover
box openings, interior fan rotation, touching source fans, connected pinched
rims, closed singular sources, attribute splits without mutation, tiny separated
sheets, winding/corner/face ordering, deterministic identities, rigid transforms
and scale, selected/unselected coverage, stale selections, invalid source
geometry, budgets and cancellation.

These are Python benchmark tests, not Unity EditMode tests, attribute-channel
preservation validation or production Cap certification. The implemented
[P2 follow-up](#p2-whole-rim-and-contiguous-arc-plane-hypotheses) analyzes whole contours and contiguous
partial-plane hypotheses, retaining the fan occurrences and junction flags
rather than flattening them into simple loops.

### P2: whole-rim and contiguous-arc plane hypotheses

Status: finished offline step of 2026-10-09, since carried into managed code.

2026-10-09, continuing the [architecture plan](CAP.md#the-plan-of-2026-10-09-working-model-data-boundaries-controls) and
[source-fan-aware boundary extraction](#p1-source-fan-aware-boundary-extraction).
Implemented in `Tools~/RemeshCapBenchmark/planes.py`. This offline stage
generates no vertices, edges or faces and preserves original source arrays.

#### Fit and evidence

Analyze a fresh P1 extraction, retaining original corner occurrences and
snapshot-bound loop selection. First fit the whole rim in a centered, scaled
float64 frame with arc-length endpoint weights. Open arcs use only their actual
edges: no artificial closure chord contributes to the fit. Weighted SVD checks
non-collinear support; normalized second/first singular-value ratio must exceed
`1e-6`. Normal signs and in-plane bases are deterministic.

The default geometric tolerance is `max(absoluteTolerance,
relativeTolerance * boundaryBboxDiagonal)`, with defaults zero and `1e-5`.
A separately reported float64 allowance is `64 * epsilon * bboxDiagonal`.
Maximum point-to-plane distance must pass, not just RMS. A tolerated whole-plane
rim also passes the existing projected crossing/contact checks. This establishes
a plane hypothesis, not a triangulated surface or a solid.

Singular P1 junctions remain `junction_resolution_required`, even if their
whole-rim fit is planar. Do not flatten them into a polygon or pass them directly
to the compound triangulator.

#### Partial-plane search

If the whole fit fails, generate candidate junctions at boundary turns of at
least 20 degrees. Refit every complete contiguous chain between these junctions,
including wraparound; chains need at least two edges. Do not stop chain growth
at the first unsuccessful shorter fit. Search for complete cyclic coverage,
with at least 20 degrees between neighboring planes.

This conservative profile searches two through four planes by default and
stops at the smallest supported count. That is a complexity prior, not proof
of the intended missing surface. Rank alternatives by summed RMS and stable
halfedge keys; retain eight by default and report the full hypothesis count and
truncation. `--min-planes` can request higher complexity if P3 later rejects all
lower-count completions. Small turns, shallow creases and curved rims may remain
unsupported rather than being forced into many faces.

Work limits are 512 edges per selected loop, 50,000 fits and 100,000 search states.
Plane counts are limited to 32 to bound recursion. Budget/cancellation refusal
marks analysis incomplete and publishes no partial current-loop hypothesis;
earlier completed loops can remain diagnostic output. P1 has its own extraction
limits. NumPy bulk operations themselves are not interruptible.

#### Known-box measurement

The [box probe](../../../Tools~/RemeshCapBenchmark/box_structure_probe.py) now reports
inferred plane hypotheses alongside its independently audited known reference
closures. Reference faces still come from the box definition, not from P2.

| Missing faces | Plane result | Supported alternatives |
| --- | --- | --- |
| One | Whole rim planar | One plane |
| Two opposite | Two separately planar rims | One plane per rim |
| Two adjacent | Unique two-plane partition | Two arcs of three edges |
| Three meeting at a corner | Ambiguous three-plane partitions | Two alternatives, each with three arcs of two edges |

In the three-face case one alternative lies on the missing `x=+1, y=+1, z=+1`
faces; the other lies on the existing `x=-1, y=-1, z=-1` faces. Both fit their
boundary arcs exactly. Plane residuals alone therefore cannot choose the Cap.
P3 must check occupied source geometry and reconstruct finite shared edges and
the absent corner. Closing each arc by a chord would skip that reconstruction.

#### Private PileOfBricks replay

The same exact 4,709-face source produces seven P1 cycles. P2 completes with
253 fits and 214 search states under the default profile:

| Loop edges, in extraction order | Result |
| ---: | --- |
| 203 | Junction resolution required |
| 10 | No supported complete piecewise hypothesis |
| 19 | No supported complete piecewise hypothesis |
| 6 | Whole-plane hypothesis |
| 3 | Whole-plane hypothesis |
| 10 | No supported complete piecewise hypothesis |
| 4 | Whole-plane hypothesis |

These are three planar hypotheses, three unsupported loops and one unresolved
junction. No source intersection was repaired and no new native Remesh result
was generated. Private source and reports remain ignored scratch files:
`_results~/cap-structure-20261009/pile-planes.json` and `p2-box-probe.json`.

#### Reproduction and validation

```powershell
python 'Tools~/RemeshCapBenchmark/planes.py' --source SOURCE.bin --output PRIVATE_PLANE_REPORT.json
# Optional selection uses loop IDs from the same snapshot's P1 report:
python 'Tools~/RemeshCapBenchmark/planes.py' --source SOURCE.bin --select LOOP_ID --output PRIVATE_SELECTION_REPORT.json
python 'Tools~/RemeshCapBenchmark/box_structure_probe.py' --output PRIVATE_BOX_REPORT.json
python -m unittest discover -s 'Tools~/RemeshCapBenchmark' -v
```

Every Options field is exposed as a CLI option, with underscores replaced by
hyphens. Exit 0 and `analysisComplete=true` mean selected loops were evaluated,
including ambiguous/unsupported outcomes; they do not mean Cap acceptance.
Exit 2 denotes extraction or work-limit refusal. Invalid inputs/options/selection
raise an explicit error. JSON records fits, tolerances, support occurrences,
alternatives, selection and refusal; `facesGenerated` is always zero.

**67/67 offline tests pass**, with NumPy 2.1.3 and Triangle 20250106 for the
existing compound tests. Fifteen new P2 test methods cover strict JSON replay,
box alternatives, curved/collinear/crossing controls, source-fan junctions,
rotation/translation/scale, winding/order, uneven subdivisions, maximum-error
outliers, tolerated noise, source preservation, selection/truncation, higher
plane counts, budgets and cancellation. Box and private-source CLIs pass.

These are Python tests, not Unity EditMode or attribute-channel validation.
Production Cap remains unimplemented. The next milestone is P3 feature
completion with source-occupation, conditioning and winding checks, followed
by patch triangulation and independent geometric/topology audits.

The [incremental follow-up](#incremental-cap-transactions) now audits supplied
planar proposals and re-evaluates neighboring hypotheses after each accepted
step. It tests continuity, local coverage, exact intersections and rollback;
it does not infer the missing feature geometry.

### Incremental Cap transactions

Status: finished offline step of 2026-10-09: the gate one tentative Cap passes before the next is planned.

2026-10-09, following [plane hypotheses](#p2-whole-rim-and-contiguous-arc-plane-hypotheses).
`Tools~/RemeshCapBenchmark/incremental.py` provides an offline transactional
gate for **supplied planar proposals**. `incremental_probe.py` replays known
box reference faces in different orders. Automatic P3 feature reconstruction,
triangulation policy and a production Cap stage are still unimplemented.

#### One tentative step

1. Extract boundaries from the current working geometry. A support arc must
   belong to that exact snapshot, contain distinct boundary halfedges and follow
   their successor order, geometric endpoints and source fans continuously.
   Wrapped arcs are supported; jumps between cycles and unresolved singular
   junctions are refused. Spatial endpoint proximity alone is insufficient.
2. Append proposed vertices and triangles without moving or rewriting protected
   positions or faces, including previously accepted Caps. Match source dtypes.
   Fit the support plane with P2's rank and maximum-residual policy, then check
   all proposal vertices against it. Refuse unused new vertices.
3. Re-extract topology. Duplicate/degenerate faces, inconsistent edge orientation
   and non-manifold edges are refused. Every selected old boundary occurrence
   must disappear exactly once; all unselected old occurrences must remain.
   New boundary edges may belong to the proposal, such as a shared missing-face
   edge. Disconnected fan counts cannot increase at any position. Every added
   face must attach over added-face edges to the selected arc; detached islands
   are refused.
4. Run bounded AABB broad phase and the existing exact triangle classifier for
   new/old and new/new pairs. Crossing, positive-area coplanar overlap and
   improper nonadjacent contact reject the step. Adjacent triangles are allowed
   only when their entire intersection stays on their shared feature.
   Previously accepted Caps are protected old geometry on the next step.
5. Recompute plane hypotheses for the changed geometry. Do not reuse old loop
   IDs or hypothetical arcs: snapshot identity and source fans have changed.
   If re-analysis or cancellation fails, return unchanged pre-step arrays.
   Only a fully audited step returns the new working arrays.

Default transaction limits: 8,192 total faces, 16,384 total vertices and 50,000
exact pair tests. P2 search budgets also apply to re-analysis. Cancellation is
checked between stages and pair tests; NumPy bulk operations are not
interruptible. Invalid array/options inputs raise an error without modifying
source arrays; an audit refusal returns `accepted=false` and unchanged arrays.
There is no Unity scene/asset mutation.

#### Known-reference measurements

| Missing faces | Orders replayed | Plane sequence after successive steps | Final reference result |
| --- | ---: | --- | --- |
| Two adjacent | 2 | One whole-plane rim, then no boundary | Same geometry in both orders |
| Three adjacent | 6 | Unique two-plane rim, then one whole-plane rim, then no boundary | Same geometry in all six orders |

The three-face fixture starts with seven vertices, so its missing corner is
not hidden in the input. The first supplied reference face introduces it.
Each final box independently passes closed-manifold and exact Cap intersection
audits and preserves its original position/face prefix.

This supports re-analysis after a step: a formerly uncertain neighbor can become
simpler when the accepted proposal supplies a finite common edge. It does not
demonstrate automatic corner discovery or prove greedy closure safe on arbitrary
models. Reference coordinates and triangles come from the known box, not from
a missing-feature solver.

#### Branching and global acceptance still required

A locally valid Cap can have the wrong intended shape. Keep working geometry
per hypothesis branch, proposal provenance and pre-step snapshots. If neighboring
completion fails, roll back that branch and try another feature graph or order
under a bounded search. Existing source intersections are unchanged and excluded
from this gate's new-pair audit; global source readiness is a separate requirement.

`accepted=true` means a supplied step passed local continuity, plane, coverage,
topology, intersection and re-analysis gates. Reports explicitly retain
`intendedShapeCertified=false` and `solidCertified=false`. An easier remaining
plane fit is not a shape certificate. Selected old occurrences decrease strictly,
but new feature edges can leave total boundary count unchanged; global termination
needs a step/search budget, not that count alone.

For production, publish only after the complete intended closure passes shape,
topology, intersection and source-readiness checks; deliberate partial closure
must be explicit. Keep original bake/material donors separate from changing
working support geometry. Caps constrain adjacent geometric completion without
becoming implicit original UV/material donors.

The [paired-rim counterexample](BRIDGE.md#why-two-rims-can-need-a-bridge-and-not-two-disks) demonstrates a stronger
limit: both separate disks on a cut torus pass this local gate, but destroy its
intended handle. Decide disk/Bridge topology hypotheses before per-rim steps;
neighbor re-analysis alone does not resolve this choice.

#### Reproduction and tests

```powershell
python 'Tools~/RemeshCapBenchmark/incremental_probe.py' --output PRIVATE_INCREMENTAL_REPORT.json
python -m unittest discover -s 'Tools~/RemeshCapBenchmark' -v
```

The CLI writes strict JSON with each order, step, fresh plane summary, audit
witnesses and final independent reference audit. Exit 0 means all supplied
reference replays passed; exit 2 means a failed reference replay. Private output:
`_results~/cap-structure-20261009/incremental-boxes.json`.

**79/79 offline tests pass** with NumPy 2.1.3 and Triangle 20250106 for existing
compound tests. Twelve new incremental test methods cover all box orders,
snapshot identities, fan continuity, preserved prefixes, transforms/scales,
rollback on crossings/overlaps, new/new and improper adjacent contacts,
unselected openings, detached faces, winding, nonplanar proposals, budgets,
re-analysis refusal and cancellation. These are Python benchmark results,
not Unity EditMode, native Remesh or bake validation.

### SandbagRoundedcorner: the selected planar disk

Status: finished offline step of 2026-10-09; the disk is in the managed Cap, see [CAP.md](CAP.md).

2026-10-09, Unity 6000.2.6f2, native library from package `e1de6e9`.
This is measured offline geometry preparation, not a production Remesh fix.

#### Exact reproduction

The failure capture records node `SandbagRoundedcorner`, resolution 64, solid
mode, initial flags 1 (Solve) and retry flags 0. Its source contains 685 vertices
and 945 faces. Native replay of both attempts reproduces captured positions and
indices exactly. Trim and Simplify had not run when the guard refused them.

| Geometry / native attempt | Boundary edges | Duplicate faces | Non-manifold edges | Disconnected vertex fans |
| --- | ---: | ---: | ---: | ---: |
| Original source | 47 | 0 | 0 | 0 |
| Unprepared source, resolution 64, Solve | 0 | 750 | 1,565 | 941 |
| Unprepared source, resolution 64, no Solve | 0 | 745 | 1,563 | 943 |
| Remove all opposed duplicate pairs from no-Solve output | 0 | 0 | 175 | 323 |
| Planar Cap support, resolution 64, Solve | 0 | 0 | 0 | 0 |
| Planar Cap support, resolution 64, no Solve | 0 | 0 | 0 | 0 |

Every duplicate group at resolution 64 is a pair with opposite winding. Removing
these pairs still leaves singular topology. The existing conservative fin
cleanup also fails to produce a valid closed surface. This is not resolved by
ignoring duplicate diagnostics or increasing resolution: unprepared runs at
32, 48, 64, 96 and 128 fail with and without Solve.

#### Source boundary and generated candidate

Source-fan extraction finds one continuous 47-edge rim with no singular junction.
It lies on the floor plane: maximum fitted residual approximately 8.04e-12,
with Y approximately 0.0002101. The explicitly selected operation is a disk Cap.

`planar_cap.py` generates 45 constrained triangles, adding no vertices and
preserving every source position and face as an unchanged prefix. It reverses
the patch winding relative to the source boundary. The independent incremental
audit accepts continuity, exact selected-rim coverage, topology and new/old plus
new/new contacts: 520 candidate pair tests, zero improper contacts. The assembled
support has no boundaries, duplicates, degenerate faces, non-manifold edges,
winding conflicts or disconnected fans.

Replaying the same native library with this generated support gives valid
closed-manifold results in **10/10 cases** (32/48/64/96/128, Solve off/on). At
resolution 64 the result has 6,012 faces, compared with 9,160 unprepared faces.
That controlled comparison supports preparing this source's missing floor
before solid voxelization. It does not establish that every open model should
be sealed or that Cap repairs every voxel topology defect.

The old/old source intersections and artistic intent are not globally certified;
the new patch audit deliberately checks only contacts introduced by the patch.
No bake, material, texture, lightmap or Simplify result was tested in this probe.

#### Reusable offline profile

The new generator requires a snapshot hash, selected loop ID and explicit disk
intent. It refuses compound/nonplanar rims, source-fan junctions, invalid
projections, stale selections, insufficient budgets and introduced contacts.
It does not classify two rims as disks versus an annular Bridge. Re-analysis
after acceptance retains remaining openings rather than closing them implicitly.

```powershell
python 'Tools~/RemeshCapBenchmark/boundaries.py' --source SOURCE.bin --output BOUNDARY.json
python 'Tools~/RemeshCapBenchmark/planar_cap.py' --source SOURCE.bin --source-hash SOURCE_HASH --loop-id LOOP_ID --intent disk --output SUPPORT.bin
```

The generator uses the benchmark's existing pinned Triangle dependency. The
complete offline suite passes 114 tests, including six box face orientations,
concave rims, retained unselected openings, nonplanar and intersecting refusals,
explicit operation intent, stale selection, cancellation/budgets and determinism.

Private evidence remains ignored under `_results~/sandbag-remesh-20261009/`:
`failure.bin`, decoded stage meshes, `analysis.json`, `cap-audit.json`,
`cap-sweep.json`, `cap-generated.log` and `tests.log`. Neither private capture
geometry nor native binaries are committed.

#### Production integration still required

Follow [the plan of 2026-10-09](CAP.md#the-plan-of-2026-10-09-working-model-data-boundaries-controls): keep synthetic support separate from original
material/lightmap donors, define selected-hole policy, preserve the support
through fitting/Trim, track its provenance and invalidation, and capture original
versus prepared geometry separately. Test Bake/Simplify and incomplete/Bridge
cases before connecting this offline generator to the editor. Existing native
topology guards stay enabled. The live package currently still refuses this
unprepared source.

### PileOfBricks: topology against geometric intersections

Status: finished diagnosis of 2026-10-09: a Cap closed by its topology can still cross the source.

Measured 2026-10-09 on a private PileOfBricks capture,
Unity 6000.2.6f2, native package af94e5860826.
This is an offline diagnostic experiment. No production Cap or native Remesh
change is published by this experiment. Source/scene assets stay untouched.

#### Baseline

The original source has 4,709 triangles and 255 boundary edges. Its voxel output
at resolution 128, Solve off, reproduces the reported failure exactly: 1,985
duplicate faces and 5,680 non-manifold edges. Solve does not resolve it.

An initial Cap of nine independent contours adds 237 triangles but creates two
duplicate source faces and three non-manifold edges. Forbidding occupied source
diagonals and existing face keys removes those defects. The constrained Cap has
zero boundary, duplicate, degenerate, non-manifold/winding edges, and disconnected
vertex fans, as verified by the actual managed RemeshTopology in isolated Unity.
Nevertheless, its voxel output still has 210 duplicates / 383 non-manifold edges
with Solve off, or 215 / 388 with Solve on. Trim keeps all 46,222 raw voxel faces.

#### Geometric audit

`Tools~/RemeshCapBenchmark` checks candidate pairs through an AABB tree and exact
integer/rational predicates on the captured binary coordinates. It distinguishes
permitted adjacency, crossings, positive-area coplanar overlap, and nonadjacent
contacts. Adjacent triangles are not blindly excluded: they may overlap beyond
their shared edge. Existing source intersections are counted independently of
new Cap intersections. The audit tested 45,040 candidate pairs in about 3.4 s.

| Face origins | Crossing pairs | Coplanar overlap pairs | Nonadjacent point contacts | Nonadjacent segment contacts |
| --- | ---: | ---: | ---: | ---: |
| Original / original | 4 | 0 | 0 | 0 |
| Original / Cap | 32 | 0 | 10 | 7 |
| Cap / Cap | 11 | 3 | 0 | 3 |

Thus the proposed Cap adds 46 crossing/overlap pairs and 20 nonadjacent contact
pairs. These are triangle pairs, not counts of independent collision regions.
The geometric gate rejects the Cap despite its valid topology.

Every new intersection/contact involves the largest Cap component (#1), with
193 triangles and a 195-vertex boundary. In XZ projection, contours #3, #5, #6,
#7 and #8 lie fully inside that outer contour. Contour #0 touches it at one
boundary vertex and has three vertices inside. Contour #2 is outside but shares
one boundary point; #4 is outside. The contained contours have opposite projected
winding from the large outer contour. This is evidence for investigating a
compound patch with interior boundaries, rather than nine independent full
patches. The contours are not perfectly planar, so XZ containment alone is not
a sufficient 3D repair rule.

The 32 original/Cap crossings all involve component #1. Cap/Cap findings are:
#1/#3: 10 crossings; #0/#1: one crossing; #1/#5: three overlaps and three segment
contacts. The original has a separate crossing segment about 0.10 units long
plus three shorter crossings; none was introduced by Cap.

#### Association with voxel defects

Cell size is about 0.01587 capture units (the native grid scale, not 1/128 in UV).
Duplicate face groups are sampled once at their centroid, not once per duplicate
incidence. Non-manifold edges are sampled at their midpoint.

| Voxel variant | Duplicate groups | Groups within 2 cells of new crossing/overlap | Non-manifold edges | Midpoints within 2 cells of new crossing/overlap |
| --- | ---: | ---: | ---: | ---: |
| 128 / Solve off | 210 | 16 | 383 | 35 |
| 128 / Solve on | 215 | 17 | 388 | 36 |

With Solve off, 104 duplicate group centroids / 184 edge midpoints have Cap as
their nearest captured face; 106 / 199 have the original source as nearest.
With Solve on those counts are 141 / 258 and 74 / 130 respectively. Spatial
proximity and the nearest face are evidence for investigation, not causality.
Most defect samples are outside the two-cell neighbourhood of measured crossings.
None of these samples is within two cells of the four original source crossings.
Correcting Cap intersections alone has not yet been shown to fix voxel topology.

#### Next controlled experiment

The following experiment was subsequently implemented and measured in
[Compound Cap results](#pileofbricks-the-compound-cap). It eliminates new geometric
intersections but leaves a disconnected vertex fan and invalid voxel topology;
it is not accepted as a production repair.

Construct a single domain for the main outer contour with its interior
boundaries, retaining the existing source islands. Handle the touching boundary
explicitly instead of treating it as an ordinary disjoint hole. Reject occupied
diagonals and any new cap/source or cap/cap intersections. Because the main rim
spans roughly 0.054 units in height, verify the patch in 3D after triangulation;
use refinement only inside the patch if its geometry needs it. Preserve the
original positions/faces and bake channels as the reference.

Rerun the geometric gate and both voxel variants on precisely the same source.
Keep the strict solid topology guard. If a geometrically valid Cap still produces
folded/contact voxel output, isolate that failure into a smaller voxel fixture
before changing native surface generation. No arbitrary bad-face deletion or
global epsilon weld is justified by this evidence.

#### Verification and evidence

- 16 Python tests: exact crossing symmetry/winding, scale/translation, tiny
  nonzero gaps, permitted adjacency versus actual overlap, nested independent
  caps, closed cube Cap, AABB candidates versus brute bounds, nearest sample
  distances, degenerate cap rejection and duplicate group counting. These run
  as a dedicated Unity Package Checks job. They are offline benchmark tests,
  not Unity EditMode tests or proof of production Cap correctness.
- Managed topology/Trim was verified earlier on the same constrained Cap with
  the actual Unity package in an isolated project.
- Private ignored evidence: `_results~/pile-remesh-20261009/intersections.json`,
  `managed-constrained.txt`, `source.bin`, `capped-constrained.bin`, native voxel
  NPZ files and `intersections.png`. No model capture is committed.

Reference: CGAL separates combinatorial manifold requirements from geometric
self-intersection checks in its Polygon Mesh Processing documentation:
https://doc.cgal.org/latest/Polygon_mesh_processing/index.html
The benchmark uses its own exact classifier, not CGAL or a new native dependency.

### PileOfBricks: the compound Cap

Status: finished offline experiment of 2026-10-09, continued by the next section.

This records the pre-connection baseline. The subsequent
[Cap branch reconnection](#pileofbricks-cap-branch-reconnection) removes the remaining input fan
without new intersections; original source crossings and voxel defects remain.

Measured 2026-10-09 on the same private source capture and native af94e5860826
as [the intersection audit](#pileofbricks-topology-against-geometric-intersections). The implementation
is an offline experiment in `Tools~/RemeshCapBenchmark/compound.py`. Production
Cap/Remesh, native libraries, project settings and source assets are unchanged.

#### Projection is part of the problem

The main 195-vertex contour has two proper self-crossings in XZ projection:
edges (1422,1319) and (1303,1327) cross (1298,1603). Slots refer to the exact
lexicographic geometric weld. These are projected crossings, not proof that
the original 3D edges intersect. An XZ constrained triangulation inserts two
constraint-intersection vertices even with zero permitted Steiner points.
The benchmark rejects this because it would split the original boundary.

Of 169 explicitly tested projection shears, three avoid these proper crossings:
`(0.1,-1)`, `(-3,0.03)`, `(-3,0.1)`. They are experiment choices, not a universal
projection policy. The published tool subsequently checks the selected projection
with exact predicates for crossings, collinear overlaps and nonadjacent contacts.

Six oppositely wound contours become interior boundaries (#0, #3, #5, #6, #7,
#8). Contour #0 shares one vertex with the main rim. The three exterior domains
are #1, #2 and #4. Original points/faces remain unchanged. No existing source
face is deleted and no source edge is split or moved.

#### Compound surface and refinement

Boundary-only constrained Delaunay at shear `(0.1,-1)` creates 259 Cap triangles
in three patches. This removes all Cap/Cap intersections and nonadjacent contacts,
but introduces three duplicate source faces, four non-manifold edges and eleven
source/Cap crossing/overlap pairs. Thus constrained 2D triangulation alone is
insufficient. The other two tested shears produce 24 and 28 such pairs.

Greedy internal diagonal flips improve some defects but stall: the first shear
still has two duplicate faces, two non-manifold edges, six crossing/overlap pairs
and four segment contacts. The other shears also fail. These were diagnostic
alternatives; the published experiment does not use that flip heuristic.

Interior refinement uses the initial face centroids and internal-edge midpoints,
without touching source constraints. The interior is lifted to capture Y
`-0.0032885705`, 0.0001 below the original minimum. This explicit floor changes
the closure shape. It is not a bake-preserving or automatically safe default.
The first 520 interior points remove duplicate/non-manifold edges but leave
four source/Cap crossings, all on one triangle below a source protrusion. One
additional local centroid refinement removes those crossings.

The final candidate adds **521 interior vertices and 1,301 Cap triangles**.
The exact audit finds **zero new crossing/overlap/contact pairs**. The original
four source/source crossings remain. Every original face retains its original
positions and ordering; the published CLI reproduces the Unity-probed candidate
with byte-equivalent position/index arrays.

#### A clean geometric Cap is still not an accepted solid

Actual Unity 6000.2.6f2 managed `RemeshTopology.Inspect` finds:

- Boundary, duplicate faces, degenerate faces, non-manifold edges and inconsistent
  edges: all zero.
- **One disconnected geometric vertex fan**, at original slot 1228, position
  `(0.019783529, 0.0000097866, -0.73250568)`. This is the inner contour #0/main-rim
  branch. Original source had two disconnected fans; the other branch resolves.

The benchmark therefore reports `capGeometryAccepted=true` but `capAccepted=false`.
A shared endpoint may be an allowed geometric contact while its face link is
still disconnected. Merely duplicating that vertex index does not repair this
geometric topology: the managed check welds coincident positions independently
of UV/normal splits. No epsilon displacement or guard relaxation is applied.

#### Actual native and managed results

Duplicate counts below are excess faces, not incidences. All rows use resolution
128. Raw and Trim counts match: Trim keeps all final-candidate voxel faces.

| Source / stage | Solve | Faces | Duplicate faces | Non-manifold edges | Disconnected fans |
| --- | --- | ---: | ---: | ---: | ---: |
| Original open source / raw | off | 65,328 | 1,985 | 5,680 | 5,188 |
| Independent constrained Cap / raw | off | 46,222 | 210 | 383 | 278 |
| Compound refined Cap / raw and Trim | off | 46,276 | 20 | 47 | 76 |
| Compound refined Cap / raw and Trim | on | 46,276 | 21 | 48 | 77 |
| Compound refined Cap / conservative fin removal | off | 46,236 | 0 | 12 | 31 |
| Compound refined Cap / conservative fin removal | on | 46,234 | 0 | 12 | 31 |

The final source and all listed final voxel outputs have zero boundary,
degenerate and inconsistent edges. Fin removal is measured on a private copy;
it still fails the manifold contract and is not a replacement for that guard.
The remaining output cannot be attributed solely to native generation: the input
still has a branch defect and pre-existing crossings.

#### Verification, reproduction and next step

- **22 Python tests** cover the exact classifier, boundary coverage/orientation,
  self-crossed projection, collinear overlap, T junctions, a compound tube with
  an interior hole under either winding, original face preservation, attribute
  splits and a closed bow-tie vertex rejected despite valid edge incidence.
- Exact candidate audit: 49,371 broad-phase pairs. Geometric acceptance passes;
  topology acceptance fails. Both predicates remain independent in the report.
- Actual managed source/voxel/Trim/fin checks run in the existing isolated Unity
  diagnostic project, not the live E: scene. Private ignored evidence lives in
  `_results~/pile-remesh-20261009/compound-refined-final-0/` and
  `compound-published/`, including captured geometry, JSON and managed logs.
- Dependency and invocation details are in the [benchmark README](../../../Tools~/RemeshCapBenchmark/README.md).
  Triangle is an external offline dependency, not an added Unity/native ABI.

Next isolate the remaining contour #0 branch, preserving its actual 3D fan
ordering. Establish whether a local surface connection can close it without
intersecting source faces or changing the authored source. Reject the candidate
if those conditions cannot be met. Only then compare native residuals on a
certified source; reduce an offending voxel neighbourhood to a smaller fixture
before changing native topology handling. The four original crossings also
need an explicit source-repair decision rather than silently being ignored.

Triangulator reference: [Triangle PSLG/holes API](https://rufat.be/triangle/API.html).
The library may split constraint segments, so the experiment verifies exact
preservation of its input projected vertices instead of assuming flags suffice.

### PileOfBricks: Cap branch reconnection

Status: finished offline experiment of 2026-10-09; the source crossings and the voxel defects it leaves are not solved by it.

Measured 2026-10-09, continuing the [compound Cap experiment](#pileofbricks-the-compound-cap)
on the same private input and native af94e5860826. This changes offline diagnostics
only. Production Cap/Remesh, source assets, native binaries and the live Unity
project remain unchanged.

#### Why the remaining branch was disconnected

At geometrically welded source slot 1228 the refined candidate has two closed
face fans, despite valid edge incidence. The original source fan endpoints are
1298/1133 and 1327/1207. The frozen directed boundary cycles instead run
1133 -> 1228 -> 1207 and 1327 -> 1228 -> 1298. A boundary cycle decomposition
at a branching vertex does not by itself encode the actual 3D source face link.
Compound projected triangulation closes the cycles but can leave disconnected
geometric vertex fans. Coincident vertex-index duplication cannot satisfy the
managed topology contract, which welds by position.

#### Controlled Cap-only connection

The optional `--bridge-branches` operation in the benchmark removes one Cap
triangle from each of two fans. Given oriented triangles `(v,a,b)` and `(v,c,d)`,
it inserts `(v,a,d)`, `(v,c,b)`, `(a,b,d)`, `(c,d,b)`. This preserves the oriented
patch boundary, all source faces and every position. There is no displacement
epsilon and no relaxation of intersection tests.

Each trial must reduce disconnected fan count without introducing boundary,
duplicate, degenerate, non-manifold or inconsistently oriented edges. Exact 3D
tests then reject any new patch/source, patch/Cap or patch/patch intersection
beyond an allowed shared feature. The stable search accepts the first passing
pair and records refusals, bounded at 256 pairs. It is not a shape optimizer;
more than two fans and defective edge manifolds are outside this operation.
After a change, the complete candidate is audited again.

The private six-pair sweep finds three geometrically clean connections. The
published deterministic search chooses Cap faces 5364 and 5378. Two triangles
become four, so the candidate has **2,936 vertices / 6,012 faces**, including
**1,303 Cap faces**. The original 4,709 faces retain their positions and order.
The CLI capture is byte-identical to the native-probed sweep candidate.

#### Acceptance and actual Unity output

The exact full audit checks 49,429 broad-phase pairs. There are **zero new
crossing, overlap or nonadjacent contact pairs**. Actual Unity 6000.2.6f2
`RemeshTopology.Inspect` finds zero boundary edges, duplicates, degenerates,
non-manifold edges, inconsistent edges and disconnected vertex fans in the input.
The remaining fan count falls **1 -> 0**.

However, the four original source/source crossings remain. Consequently
`capAccepted=true` but `solidCandidateAccepted=false`; the compound CLI exits
**2**. A clean Cap must not turn an intersecting source into a certified solid.
This new flag is a topology/intersection gate, not a component-volume, shape or
bake-quality certificate.

All three clean sweep variants give the same defect counts at resolution 128.
The chosen candidate was also run through the actual managed native wrapper,
Trim and conservative fin cleanup in an isolated Unity project:

| Stage | Solve | Faces | Duplicate excess faces | Non-manifold edges | Disconnected fans |
| --- | --- | ---: | ---: | ---: | ---: |
| Raw and Trim | off | 46,276 | 20 | 47 | 76 |
| Raw and Trim | on | 46,276 | 21 | 48 | 77 |
| Fin cleanup | off | 46,236 | 0 | 12 | 31 |
| Fin cleanup | on | 46,234 | 0 | 12 | 31 |

These counts match the previous fan-defective compound candidate. The output
position/index arrays and exact triangle multisets do differ; matching aggregate
counts are not a claim of identical output geometry. Trim preserves all raw
faces. Fin cleanup still fails the topology contract. All listed outputs have
zero boundary, degenerate and inconsistent edges.

#### Verification and next experiment

**29 offline tests** cover the previous predicates and compound cases, plus a
synthetic two-tetrahedron branch: accepted Cap-only reconnection under both
windings, source/position preservation, full intersection checks, refusal when
all connections intersect, bounded refusal, protected source fans, idempotence,
open-edge rejection and attribute-split rejection. An end-to-end audit test
also refuses the solid gate for intersecting original tetrahedra despite a
separate geometrically clean Cap and closed manifold topology.

Private captures and logs are ignored under `_results~/pile-remesh-20261009/branch/`
and `branch-published/`. Reproduction options are in the
[benchmark README](../../../Tools~/RemeshCapBenchmark/README.md). These probes do not
save, restart or modify the live E: scene. No production Cap default is changed.

The next isolation step is the original four crossings: on a separate private
source-preparation candidate, repair the implicated source patch explicitly and
measure geometric deviation, winding, full intersections and topology before
running Remesh again. Source retriangulation must remain separate from Cap-only
closure. Only after a geometrically clean input exists can native residuals be
isolated reliably; an offending voxel neighbourhood should then become a small
regression fixture before native topology changes.
