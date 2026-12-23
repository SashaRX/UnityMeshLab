# Planar Cap in the Unity Remesh pipeline

Managed integration is opt-in. In the stage Remesh of Remesh & Bake tick **Close holes**
and choose a **Method**. **All holes** (on by default) closes every one; without it
**Hole numbers** takes a list with commas (`0` for the single SandbagRoundedcorner floor
opening). Numbers start at zero, ordered by the lowest welded vertex in each oriented
boundary cycle. They belong to the current filtered capture: after a change of the source
press **Read Model** and read them again in the list **Hole**.

The tab speaks of holes and lids, the code and this document of rims (loops, contours),
Caps and Bridges:

| In the tab | Here and in the code |
| --- | --- |
| Method: Flat lids | `RemeshClosureMode.Caps`, a planar disk per rim |
| Method: Curved lids | `SurfaceCaps`, a disk that bends with its rim |
| Method: Join two holes | `Bridge`, exactly two rims |
| Method: Automatic | `Automatic`: a Bridge only for a unique mutual collar partner, else local Caps |
| Lids over a corner | `planarCapLocalPlanes`: a nonplanar rim with one supported decomposition into continuous planar patches; Automatic does it without the switch |
| Flatness tolerance | `capPlaneTolerance`, the plane tolerance |
| Lids when joining fails | `bridgeCapFallback`, [separate Caps after a refused Bridge](BRIDGE.md#optional-planar-caps-after-bridge-refusal-revision-13) |
| Fit to original | `solve`, called Solve in the measurements |

The last four stand in the stage's Fine-tuning. Unsupported geometry and exhausted search
budgets leave the affected rims open. So do ambiguous partners, unless **Lids when joining
fails** is on: then each rim is tried with a flat lid of its own, and stays open where that
is refused too.

## Revision 16: many rims, curved disks and thin skin pairs

Automatic preparation no longer refuses every selection above 16 loops. Partner
analysis reserves at most two million edge comparisons and visits at most 200,000
rim pairs. A contour whose partner search is incomplete stays open with a work
budget reason; already completed independent contours remain eligible. No pair
or disk is inferred from an incomplete search. Cancellation is checked throughout.

Local planar arc decomposition no longer has a separate 16-edge guard. Its
existing state/plane-fit/support-sample budgets still apply. When an independent
Automatic contour has no accepted local planar solution, discard the complete
tentative proposal and try an audited Surface Cap on the original fixed rim.
That disk search remains limited to 64 edges and 4096 candidate ears; contact
with fixed input faces is cached only as negative evidence. Contacts with earlier
tentative ears remain branch-dependent, and the final patch is audited again.
Bridge refusal fallback remains an explicitly enabled, independent planar disk.

Automatic Bridge evidence also recognizes the opposing skins of a thin sheet.
Every rim edge must have a close, oppositely wound counterpart with opposite
adjacent face normals and separation across the surface normal; both directions
must pass the same test. This uses one quarter of the shorter local edge length
as the maximum separation. It proposes an annulus, which still has to pass full
topology, remaining-boundary, Euler/component and exact contact audits.

Imported Read/Write-disabled mesh buffers use
`UnityEditor.MeshUtility.AcquireReadOnlyMeshData`. Ordinary capture no longer
requires two importer changes or triggers dependent Bakery/prefab imports.
The compatibility importer fallback remains for unavailable Editor snapshots.

Captured saved-setting checks (2026-10-10):

| Input | Original rims | Added faces | Remaining edges / refused rims | Native Remesh faces |
| --- | ---: | ---: | --- | ---: |
| Volvol_Truck | 7 | 66 | 0 / 0 | 285,936 |
| Playground | 34 | 416 | 0 / 0 | 329,312 |

Each replay retains the exact donor corner positions and original arrays. Every
closed support component passes the volume audit; native output passes closed
manifold topology at the captured settings. Playground's two 30-edge skin rims
are joined with one Bridge instead of intersecting disk Caps. These measurements
validate preparation and native Remesh, not texture Bake or final UV quality.
`RemeshCapBudgetTests` accepts decoded private captures via
`MESH_LAB_CAP_BUDGET_ROOT` and exports the support and native check report.

The following revision-specific measurements describe their historical budgets.

## Revision 9: sequential planar arcs and explicit tolerances

When neither a two-plane split nor an audited three-plane corner succeeds, local
Cap tries a bounded disk decomposition into continuous planar arcs. This also
handles parallel planes without constructing an artificial common apex. Every
patch needs at least four supported vertices; arbitrary triangular fans remain
unsupported. Source positions and the configured **Flatness tolerance** are
preserved. The changed boundary is re-extracted and checked after every patch.

The revision-9 fallback searched rims of at most 16 edges, with 2048 contour states, 32768
plane fits, two million support samples and at most 128 minimum-patch plans per
state. All minimum-patch plans undergo the existing topology and exact contact
audits. Different surviving triangulated surfaces or exhausted budgets refuse the
whole contour; more complex plans are not tried after minimum plans fail. Other
independent contours still continue, and the solid/native guards are unchanged.

The frozen `FairStall_Steps` input has 203 donor vertices, 110 faces and one
12-edge rim. At its saved tolerance `1e-5`, no supported complete planar closure
exists. At explicitly selected tolerance `0.002` in capture coordinates, the
existing two-plane method adds 10 faces in two patches without moving vertices.
Native Remesh at resolution 64 passes closed topology with Solve off and on
(11210 triangles each). This tolerance is specific to the captured model; the
tool does not automatically widen it for other objects.

The `Garbage_Chute` capture benefits from the new arc fallback at its original
`1e-5` tolerance. With production element-scoped contacts, all five contours close:
66 added faces in nine patches, zero open edges, valid closed volumes. The legacy
strict contact oracle adds 52 faces and still refuses the two affected contours.
Closure support acceptance does not certify downstream native union geometry.

## Visual preparation and multiple holes

Press **Read Model** before **Remesh**. The stage **Holes** of the 3D view shows
original faces grey, individual closure patches orange/purple and the original rims
cyan; **Faces shown** leaves only the original or only the lids. Refused contours are
red; pick one in the list **Hole** to read the refusal reason. The summary says how many
holes are closed and how many still open, and the log and v3 geometry captures retain
their original loop numbers and reasons. **Hole** highlights all contours or one named
node/hole at a time, by the numbers **Hole numbers** takes; **Find hole** and **Only
holes not closed** shorten the list.
Preparation does not run the native plugin and permits unselected openings to
remain. Solid Remesh checks completeness afterward, and one hole left open refuses the
run; the refusal preserves this preview. Source FBX, imported meshes and scene renderers
are not modified. The viewport camera is not reframed when changing stages.

Closures run sequentially: one selected contour or one explicit/mutually matched
Bridge pair at a time. Each candidate is audited against original faces and
previous accepted patches. Local two-plane closure re-extracts the changed rim
after its first patch. Completion reports the original loop number and selected
loops completed (a Bridge completes two). Initial loop numbers are local to each
filtered node when Keep hierarchy is enabled.

Production preparation accepts each contour independently. A refused contour does
not undo previous closures or prevent later independent contours from being tried.
A two/three-plane Cap or Bridge remains atomic: if any part fails, its entire
candidate is discarded, including generated vertices, patches and contact counts.
Cancellation and invalid source topology still stop the preparation. Invalid or
repeated selection entries are skipped with a warning and the available loop
range; valid explicitly listed Caps continue. If no valid IDs remain, preparation
shows the original contours without adding closures. Invalid Bridge selections
never infer a replacement pair. Loop numbers are contour IDs, not a hole count.
Offline callers keep strict whole-operation refusal by default;
`continueOnRefusal` opts into the same partial result used in the editor.
To inspect a subset, enter its loop numbers and prepare it separately. Caps and
Automatic support more than 16 loops; Automatic bounds actual partner-search work.
Other limits are 512 edges
per rim, 4096 added triangles per preparation, 200000 source vertices, 1200000
source indices and 2000000 contact trials. These are refusal limits, not silent
truncation. Analytic controls close 1, 16 and 32 independent box openings and verify
separate patches, per-loop completion order and unchanged donor geometry. Mixed
controls cover failures before/after successful caps, compound rollback, failed
Bridge pairs and oversized rims beside small valid openings. The frozen Bush_19
contact with face 26 remains refused and inspectable without changing its donor.

## Revision 8: contact audits follow connected geometric elements

Production preparation uses edge-connected face components after position weld,
not renderer or material identity. Original faces and already accepted synthetic
faces on a different element are excluded from the closure contact audit and its
pair budget, even inside one imported Mesh. Same-element faces and every new face
of the current candidate remain protected. A Bridge protects both participating
elements; subsequent candidates use the accepted topology, so a Bridge joining
two elements also joins their future contact scope.

The source and prepared face-element maps and excluded-pair count are stored in
v3 captures. Excluded pairs are not reported as proven intersections. The
Garbage_Chute capture has contour 4 on element 472 while face 467 belongs to
element 400: the unrelated face no longer refuses that Cap. Unsupported local
plane decompositions still remain open with their reasons. Native output topology
checks and the requirement for closed solid support are unchanged.

Offline array callers retain the strict/renderer-scoped legacy oracle by default;
`elementScopedContacts: true` reproduces the editor policy independently of
`continueOnRefusal`. No source vertices, material assignments or UV channels are
modified by element classification.

## Legacy renderer-scoped contact policy (revision 5)

The legacy policy uses original face ownership from the capture in
Cap/Bridge preparation. Ownership identifies a captured renderer instance, so
two instances of the same shared Mesh asset are distinct donors. Filtering keeps
that provenance. A closure derives its owner set from the original rim faces;
a Bridge includes owners of both rims.

An exact improper contact with an original face from another known donor is
reported as a warning and does not stop preparation. Contact counts and the first
added/source face pair are recorded with source face owners in capture metadata.
These contacts do not affect donor attributes or the synthetic-face mask. The
Bridge and compound searches report contacts from their accepted candidate only.

In that legacy policy, contacts with the closing donor, unknown ownership and any other newly generated
patch remain strict. Earlier accepted patches never become original donors during
incremental closure. Existing preflight, winding, fan, boundary, budget and native
output checks remain in place. Offline array callers without ownership keep strict
contact auditing; old private captures do not fabricate missing mesh identities.

The analytic external-mesh controls cover planar, two-plane, three-plane and
Bridge preparation. A full native replay of the closed box plus an intersecting
tetrahedron at resolution 64, Solve off, produced nine open edges at that revision,
and the native output guard refused the result although the Cap support was valid and
closed. Since the occupancy recovery ([SOLID_RECOVERY](SOLID_RECOVERY.md)) the same input
gives a valid closed surface: `NativeGuardRecoversMeasuredUnionOfIntersectingClosedDonors`.

## Revision 3: Bridge, three planes and projected masks

- `RemeshBridge` enumerates cyclic seams and two best monotone zippers per seam.
  Unequal rims keep every source border vertex and edge. Each candidate must be a
  single annulus, preserve remaining boundaries, and pass exact new/source and
  new/new contact checks. Limits: 64 edges per rim, 100,000 DP states and the
  shared two-million pair-trial audit budget. Budget exhaustion rejects even a
  provisional winner. The selected strip is scored geometry, not a guarantee of
  authored shape.
- `RemeshCompoundCap` partitions one rim into three continuous planar arcs and
  intersects their planes in double precision around a local origin. It adds one
  corner in geometry-only support. Each patch is audited against freshly changed
  boundaries and all existing faces. Different surviving corners are ambiguous.
  The search is bounded to 64 rim edges, 32,768 fits and two million samples.
  Arbitrary four-or-more-plane feature graphs remain unsupported.
- Revision-12 Automatic mode permitted at most 16 selected rims. At least 80% of each rim's
  edge co-normals must point toward its unique partner with dot > 0.6. Opposite
  box holes grow away from one another and use Caps; a cut torus uses Bridge.
  This evidence selects a candidate family; the independent audits still apply.
- Support patch IDs project to the remesh, then to the fitted simplified mesh
  with normal-filtered interior samples. This is a geometric mask estimate,
  not exact native triangle ancestry. Unanimous samples identify closure or
  original surface; mixed/uncertain faces remain a separate orange mask.
- **Show lids** at the stage Simplified displays the mask. Shift-click picks a
  connected region. **Pick Lids by Area** picks pure closure regions up to **Largest lid
  (m²)**, their total world-space area; native/UV vertex seams do not split a region.
  **Pick All Lids** picks every pure closure face. Mixed regions are never picked by
  either: pick them by hand.
- **Remove Picked Lids** edits only working optimized geometry and
  invalidates Normals & UV and Bake. **Put Lids Back** restores the exact
  optimized baseline until the next Simplify/Remesh run. Original scene meshes,
  captured attributes and material/lightmap donors are never edited.
- Baking continues projecting rays to the original/full donor. No synthetic
  material fill or hole closing is added during projection; misses remain explicit.

Solid voxel preflight now removes only safe coincident opposite-winding fin pairs
and accepts the result only after complete closed topology and volume checks.
Sandbag at 256 succeeds for Solve off/on in the frozen replay; native raw output
still contains the fin pair. This is a guarded cleanup, not a general native
non-manifold repair. Native UV conditioning and shape-preserving packing are
documented [separately](ATLAS_CONDITIONING.md).

Validation on 2026-10-09: 468 EditMode cases passed, zero failures, two
platform/shader skips; all 115 independent offline Cap/Bridge tests passed.
Native CI CTests passed on Windows, Linux and macOS. New fixtures cover all eight
three-plane box corners, transformed/reversed winding, explicit/automatic torus
closure, opposite box disks, unequal Bridge rims, obstacle refusal, projected
mask classes, world-area regions and removal/restoration invalidation. Both
FBX reference-build variants and static dependency/identifier gates pass.

## Local two-plane closure (revision 2)

Every boundary sample is tested against its support plane. Noncollinear evidence
must exceed a relative cross-product conditioning threshold of 1e-12; maximum
plane residual is bounded by the rim bounding-box diagonal times 1e-3 or by **Flatness
tolerance**, whichever is larger (1e-5 before Cap revision 10). Only rim
turns of at least 20 degrees may be arc endpoints, avoiding subdivision-generated
fake junctions. Each arc must contain at least two edges, and its plane must
differ from its neighbor by at least 20 degrees. The analyzer enumerates all
endpoint pairs within 32,768 fits and two million support samples. Exhaustion
refuses the run; a first found hypothesis is never accepted from an incomplete
search. This is geometric evidence under explicit disk intent, not a certificate
of the missing surface's intended shape.

A unique two-plane decomposition closes the first ordered arc with the existing
constrained triangulator, using a new endpoint chord. Its exact boundary edge set
must equal the old set minus that arc plus the chord. All new/source and new/new
contacts and vertex fans are checked before accepting the patch internally.
The algorithm then extracts the actual updated contours, finds the directed new
chord, and requires the remaining contour to be wholly planar. The second patch
is audited against the original surface and the first patch. Contact-pair budgets
are cumulative across all local patches. Failure returns no prepared support and
never modifies the donor. Three-plane reconstruction, feature intersections,
automatic Bridge choice and freeform hole filling are outside this option.

Unity 6000.2.6f2: the first focused run passes **52/52** Cap cases, comprising the
existing 23 and 29 local controls. All 12 adjacent pairs of missing box faces close
with four triangles on the two known reference planes. Rotation, translation,
scale, reversed winding, uneven rim subdivision, seam-split vertices, unselected
components, obstacles on either patch, ambiguous support and cancellation/budgets
are exercised. Native Voxelize -> Trim -> Simplify -> Unwrap passes with Solve off
and on: 10,092 voxel faces -> 12 simplified faces -> six charts. The optional real
Sandbag replay confirms identical prepared geometry in disk and local modes.

The separate offline Bridge benchmark also passes equal and unequal torus rims,
and refuses disk-shaped box openings and an occupied torus gap. It tests explicit
annular intent and genus preservation; it is not a production Unity Bridge stage.
Eight known-reference sequential Cap replays (two orders for two faces, six for
three faces) also pass. Three-face replays use supplied reference patches; they
do not imply automatic three-plane generation. Current local evidence is under
`_results~/local-cap-20261009/` (ignored).

The broader `Remesh` EditMode filter runs **396 cases: 393 passed, one failed,
two skipped**. The failure is the pre-existing DiagonalBox native unwrap described
below. Skips require the Android DXT5nm harness and both Standard/URP shaders.
The newly discovered request-budget fixture had retained a six-argument reflection
call after Cap added a seventh support parameter; supplying null support restores
its existing per-pixel/per-stratum assertions. Both reference C# build variants
pass, as do **115/115** offline cases, identifier and tool-dependency checks.
After clarifying the exact-predicate comparison contract and conditional blocks
reported by Sonar, **111/111** Cap and request-padding EditMode cases pass again;
both reference build variants also pass. The predicate arithmetic is unchanged.

The updated E-project package also passes the live probe: revision 2 adds four
triangles in two local patches to the synthetic adjacent-face box, with two fresh
plane checks. The real Sandbag FBX completes Remesh -> Simplify -> Unwrap -> GPU
Bake with the local option enabled: 188 welded copies, 45 Cap faces, 6,012 voxel
faces, 952 simplified faces and 37 charts. Its source file, meta, captured donor
channels and scene dirty state remain unchanged. Bake retains the measured
21,604 complete misses (19,235 Cap-associated) and 2,917 partial misses. No new
surface donor is invented; all temporary pipeline objects are disposed.

## Geometry and donors

Preparation runs after small-part filtering. It uses the existing
`MeshGeometry.WeldPositions` exact position primitive before extracting contours,
and compacts the geometry-only support. The UV-aware Transfer weld intentionally
retains attribute seams and is not a physical boundary weld. There is no distance
threshold, averaging, or modification of the captured donor arrays. Original
positions, UV0/UV2, normals, tangents, colors and material/lightmap references stay
in `node.source`; `node.support` holds the welded geometry and synthetic face range.

A selected contour must be continuous, single-fan, simple in projection and wholly
planar (maximum residual <= longest chord * 1e-3 or **Flatness tolerance**, whichever is
larger; non-collinear support required).
Constrained ear clipping retains every boundary edge/vertex. Exact Lawson incircle
flips improve interior diagonals without changing those constraints. New triangles
are wound opposite the source rim. Preparation is transactional: no candidate is
returned until topology/coverage and new/source plus new/new contact audits pass.

Contact decisions use rational predicates over the exact binary32 coordinates,
with conservative AABB rejection. Shared edges/vertices allow only contact on that
simplex; improper adjacent overlaps also fail. Limits: 200,000 source vertices,
400,000 source faces, 512 edges per rim, 4,096 added faces, two million contact-pair
trials and two million ear-search trials. Cancellation is checked throughout.
These local gates do not audit all old/old intersections or certify intended shape.

The solid pipeline additionally requires closed oriented nonzero-volume components.
Partial selection may be analyzed by the managed generator, but cannot feed this
solid Remesh integration. *Box per part* skips preparation. *Model surface* with Two-sided
shell skips it as well; *Rough hull* is a solid operation and can use it. Multiple disks can use
**All holes** or explicit hole numbers; torus band gaps needing Bridge and unsupported compound
holes are not inferred or silently sealed.

Voxelize, Trim and source-fitted Simplify all use prepared support. Bake and cage
queries continue to use the original donor. Missing Cap texture projections follow
the existing policy: magenta for LOD0 misses; proxy empty texels use existing alpha
zero/neighbor fill. No synthetic UV/material donor is invented. Separate counters
report Cap-associated covered, missed and partially projected texels on CPU and
GPU evaluation. This association uses nearest support face at target centroids,
not exact provenance after voxelization/decimation.

Cap enablement, loop selection and algorithm revision invalidate Remesh and its
downstream stages. Managed support lives with its node; clear/dispose drops it.
No source scene objects or source mesh assets are edited by preparation.

### Small plane deviations and complete selection (revision 4)

New settings select `all` boundaries by default when Cap is enabled. Existing
serialized numeric selections remain unchanged. The UI exposes **All holes**
and **Flatness tolerance**. The latter defaults to `0.01` in source-local units (`0.00001` before Cap revision 10; saved
settings that hold the old default migrate, [why](CAP_RESEARCH.md#near-planar-source-rims-relaxed-tolerance-2026-10-10))
and sets a minimum for plane fitting in planar/local/three-plane preparation.
Boundary positions remain unchanged, relative plane tolerance still applies,
and exact topology/intersection checks remain mandatory. The tolerance is part of
the Remesh cache key. Open-support errors report the remaining boundary count;
zero-volume errors are reported separately.

Frozen Park_Bench_A and BulletinBoard failures from 2026-10-09 exposed both an
overly strict plane fit and selection `0` leaving other holes open. The fixed fit
accepts the captured micrometre deviations, but full closure **still refuses**
because some proposed Cap faces intersect original geometry. Park has 10 rims:
3, 4, 6, 8 pass individually; 0, 1, 2, 5, 7, 9 fail contact checks. Bulletin has
4 rims: 0, 2, 3 pass; 1 fails. All ear-clipping start rotations without Delaunay
refinement were also tested and did not resolve those contacts. This experiment
was not shipped. No intersection guard was relaxed.

The private regression `UserFrozenCapFailuresPreserveDonorsAndRefuseIntersectingClosure`
uses `MESH_LAB_CAP_FAILURE_SOURCES` with semicolon-separated decoded Park and
Bulletin `source.bin` paths. It verifies whole-operation refusal, donor preservation
and successful non-intersecting subsets, rather than claiming solid Remesh works.
The MilitaryGabion capture named in the supplied log was already pruned from the
bounded failure cache and was not replayed.
The combined local Unity battery (including reverse UV/preview/export regressions)
passes 309 checks with no failures and seven unavailable private fixtures skipped.
The four Park/Bulletin full-refusal and partial-closure checks were executed.

## Diagnostics

Accepted preparation writes original and prepared geometry separately to
`%TEMP%/meshlab-uvmerge/cap/`. Failures during preparation, Voxelize and Simplify
retain original donors; when support is available they use capture **version 3**
with slots `source`, `prepared`, `raw`, `input`. Version 2 retains its original
three-slot meaning. The decoder accepts both versions. Settings carry explicit
disk intent/selection and metadata records `capRevision`. Private captures remain
outside the repository.

## Measured integration limits

The frozen SandbagRoundedcorner source has 685 attribute vertices, 945 faces and
one 47-edge planar bottom rim. Managed preparation welds 188 vertex copies and adds
45 triangles. Native remesh, Trim, Simplify and Unwrap succeed at **64 and 128**, both
Solve off/on, with the captured 512 atlas and chart merging enabled.

Two limits measured then were solved later. At **256** both attempts produced one
duplicate face, two non-manifold edges and three disconnected vertex fans: the fin
cleanup removes them (`PrivateSandbag256RepairsOpposingFinBeforeTrim`). The test
`DiagonalBoxKeepsCollapseBudgetAndUnwrapsWithoutOverlaps` failed with unmapped native
UV vertices: [atlas conditioning](ATLAS_CONDITIONING.md) mended that.

Run optional real-source replay by setting `MESH_LAB_CAP_SOURCE` to decoded
`source.bin`, then running `RemeshPlanarCapTests` in the actual Unity EditMode runner.
Without that variable the six private cases are skipped; public analytic controls
still run. Local evidence is under `_results~/cap-integration-20261009/` (ignored).

## Actual Unity/project verification

Unity 6000.2.6f2: **23/23 new Cap EditMode cases pass**, including seam-split
geometry preservation, concave constraints, obstacle/adjacent contacts, donor
channels, missed synthetic projections, v3 capture and private native trials.
The broader selected Remesh battery passes **211/212**; the sole failure is the
pre-existing DiagonalBox UV failure reproduced on the untouched baseline above.
Both reference C# build variants compile; **115/115** offline cases pass, including
backward-compatible v2 and separate v3 prepared-slot decoding.

The real SandbagRoundedcorner FBX in the E project completed all four stages with
Cap at 64, Solve on, 512 atlas, nine bake samples and GPU projection. Result:
6,012 voxel faces, 952 simplified faces, 37 charts; original FBX and `.meta` hashes,
captured geometry/UV0/UV2/normals/tangents/colors/material IDs all remained unchanged.
The probe disposed every preview/result object and did not save meshes or scenes.

Bake is **not artifact-free**: 152,196 covered texels, 21,604 complete misses and
2,917 partial misses. Nearest-support association reports 26,622 Cap-covered texels,
19,235 Cap misses and 775 Cap partial misses. The new floor has no original textured
surface across most of its area. Geometry preparation therefore resolves the
original solid failure, while a deliberate synthetic-surface texturing policy
remains the next work item. These misses are visible, not hidden by invented UVs.

## The plan of 2026-10-09: working model, data boundaries, controls

Status: P0–P2 are carried out offline, planar Caps, the local two- and three-plane corners, the Bridge and their selection in managed code (above). Arbitrary feature graphs (P3) and unbounded compound reconstruction are not. The data boundaries and the regression controls still hold.

2026-10-09. Branch `codex/remesh-and-bake`, PR #225. This follows
[the research](CAP_RESEARCH.md). Managed revision 3 now supports
selected planar disks, local two-plane and three-plane corner caps, explicit
annular Bridge and opt-in automatic method selection from mutual collar evidence.
Post-Simplify closure masks are projected from the remesh and grouped by world
surface area for reversible removal. The current integration is above.
The architecture and earlier experiment notes below remain useful context;
arbitrary feature graphs and unbounded compound reconstruction are not complete.

### Working model

One opening is an **oriented boundary domain**, potentially with several loops,
surface regions and missing feature edges. It is not necessarily one polygon in
one plane. Reconstruct its surface structure before choosing its triangulation.

```mermaid
flowchart TD
    A[Captured source geometry and attributes] --> B[Geometry connectivity and source fans]
    B --> C[Directed boundary domains]
    C --> T[Disk, annular Bridge and compound topology hypotheses]
    T --> D[Whole-plane and partial-plane hypotheses]
    D --> E[Missing feature edges and patch domains]
    E --> F[Constrained triangulation and interior refinement]
    F --> G[Full topology and intersection audit]
    G --> H[Accepted Remesh support with face provenance]
    H --> I[Voxelize, Trim and geometric fitting]
    A --> J[Original material and lightmap donors]
    I --> K[Simplify and Unwrap]
    K --> L[Bake with explicit synthetic-surface policy]
    J --> L
```

Alternative hypotheses and refusal reasons remain available until a complete
candidate is validated. Detection, reconstruction and acceptance must have
separate outputs. A fitted plane is evidence, not an accepted face.

### Current code: reuse and gaps

| Current component | What exists | Architectural consequence |
| --- | --- | --- |
| `Tools~/RemeshCapBenchmark/failure_capture.py` | Replays version 2 source/raw/input positions and indices plus metadata. | Reuse exact stage geometry. It captures no UV, normals, tangents or material assignments; attribute preservation needs separate managed tests. |
| `topology.py::inspect` | Exact-position connectivity, edge incidence/winding, duplicate/degenerate faces and disconnected fan counts. | Reuse as an independent audit. Counts and bad positions do not provide ordered boundary halfedges or source-fan traversal. |
| `compound.py::validate_boundaries` | Checks supplied directed cycles against every source boundary edge. | Current experiments depend on external JSON cycles. Selected-opening closure needs a domain-scoped coverage contract while preserving unselected boundaries. |
| `compound.py::generate` | Explicit shear/floor, projected triangulation and interior refinement; geometry auditing. | Retain as a measured comparator. It remaps to welded slots and verifies source face geometry, not preservation of original attribute/index arrays. Its global-floor surface and winding-based grouping are not the new local solver. |
| `branch.py::reconnect` | Bounded two-fan Cap-only reconnection with exact changed-patch checks. | A specialized candidate operation; it is not boundary extraction or an arbitrary source repair. |
| `intersections.py`, `analyze.py::scan` | AABB broad phase and exact triangle classification, including improper adjacent overlaps. | Reuse offline narrow-phase acceptance and distinction between existing and introduced defects. |
| `Editor/Geometry/RemeshTopology.cs` | Managed geometric topology inspection and strict native-output guards. | Keep guards. Offline exact-zero area and managed area policy must be compared explicitly, rather than assumed equivalent for slivers. |
| `Editor/Core/TriangleBvh.cs` | Ray and nearest-point queries, including normal/facing filtering. | Current public API does not expose triangle-AABB candidate enumeration or an exact triangle-triangle classifier. Cap intersection certification cannot be replaced by raycasts. |
| `Editor/Remesh/RemeshPipeline.cs` | Four stages; captured `node.source` feeds voxelization, Trim, surface fitting and baking. | Add preparation inside Remesh initially, with distinct geometric support and original bake references. No new public stage/asmdef is needed for the prototype. |

No native ABI change is required to experiment on position/index arrays before
voxelization. Native topology defects remain a separate investigation, even if
an input Cap passes its own guards.

### Proposed data boundaries

Names below describe responsibilities, not types already shipped in the package.

| Data | Required contents and invariants |
| --- | --- |
| `SourceSnapshot` | Original positions/indices and attribute references, capture-space transform, node identity and content identity. Freeze after the existing source-filter stage. |
| `ConnectivityView` | Virtual geometric slots, mapping back to original corners, edge incidents and oriented fan adjacency. Never rewrite the original snapshot merely to weld the analysis view. |
| `BoundaryDomain` | Ordered directed halfedge occurrences `(face, corner, fan)`, loop membership, selected-opening intent, collar and preexisting defect references. Stable identity is tied to a specific snapshot. |
| `ClosureHypothesis` | Grouped boundary rims, disk/annulus/compound operation, source collar evidence, patch topology and expected assembled components/genus when intent is known. Planarity alone cannot select this operation. |
| `PlaneHypothesis` | Local origin/normal, support edge intervals, rank, maximum/RMS residuals, scale, tolerance and evidence. Partial support respects cyclic ordering. |
| `FeatureGraph` | Existing junctions, proposed finite missing edges, proposed two-/three-plane intersection vertices, patch adjacency and explicit constraints. Every proposed feature has provenance. |
| `PatchPlan` | Closed domains/inner boundaries, fixed border and shared feature edges, winding, chosen construction method and refinement/search budgets. |
| `CapCandidate` | Added positions/faces plus an original-corner mapping, patch IDs, synthetic-face flags and the hypothesis that produced them. Original source arrays remain unchanged. |
| `CapAudit` | Independent preservation, coverage, topology, geometry and shape-prior results; existing defects; rejection witnesses; budget/cancellation status. |
| `RemeshSupport` | Validated assembled geometry and source/synthetic provenance. Read by geometry stages; never silently appended to original material/lightmap donors. |

Allow several vertex indices at one boundary position for attribute purposes,
but validate the geometry after exact position welding. Preserve original face
prefix and attribute arrays under Cap-only operation. Local source repair has a
different explicit edit map and must not claim that contract.

Suggested offline module responsibilities, introduced only as their milestones
are implemented: `boundaries.py`, `planes.py`, `structure.py`, `local_cap.py`.
Keep existing auditors independent. The eventual managed counterparts belong in
`Editor/Geometry/` and operate on snapshots, without direct scene/asset mutation.

### Structure recognition

First classify possible closure topology across boundary domains. Two rims may
need one annular Bridge rather than two independent disks. The [torus-band
counterexample](BRIDGE.md#why-two-rims-can-need-a-bridge-and-not-two-disks) passes all local gates with either closure,
but only the Bridge preserves its intended handle. The open source signature
alone cannot choose: a box missing opposite faces has the same open signature
and needs disks. Keep operation alternatives and explicit intent ahead of local
plane fitting and sequential acceptance.

First test the complete contour. A plane requires non-collinear support;
maximum distance limits matter in addition to RMS. Weight by arc length so
uneven edge subdivisions do not dominate. Center computations in the local
capture frame and retain float32 conversion checks.

If one-plane support fails, generate and compare bounded hypotheses for
contiguous planar chains. Refit the complete chain when extending it. Cover
every boundary occurrence, handle wraparound, merge compatible neighbors, and
penalize unnecessary segmentation. A smooth curved rim must not become many
small planar faces simply because each short chain admits a fitted plane.

Do not require exactly three edges per region. Two nonparallel straight edges
already span a plane, but whether it describes a missing face requires further
structural evidence. A collinear chain cannot select a unique plane. Box side
normals are also not expected to equal the missing face normal across a corner.

Then build a constrained feature graph. Two plane intersections propose a line;
boundary junctions and patch closure must establish its finite edge. Three
independent plane intersections may propose a new corner. Check conditioning,
domain membership, winding, collisions and occupied source edges/faces before
accepting either. Near-parallel planes or several plausible graph completions
produce alternatives or an explicit refusal. Right-angle assumptions are a
box-specific prior, not a global rule.

Complete one planar patch tentatively inside a hypothesis branch, then audit its
continuous source-fan support, selected/unselected edge coverage and exact
new/source and new/Cap intersections. Re-extract the changed boundaries and
plane hypotheses: the added common edge may disambiguate the neighboring patch.
Never reuse old snapshot-bound loop selections. Roll back the branch if later
completion fails, rather than treating an earlier locally valid face as proof
of the intended surface. Preserve the original donor geometry throughout.

Compare candidates using geometric residual, evidence, shape consistency and
model complexity under fixed budgets. Report the terms; do not publish an
unvalidated numeric confidence threshold. A best-scoring rejected candidate
remains rejected.

### Initial analytic measurement

`Tools~/RemeshCapBenchmark/box_structure_probe.py` uses an axis-aligned box of
side 2. It fits the whole boundary with an arc-length-weighted least-squares
plane. The restored faces are **known reference geometry**, supplied from the
box definition, not automatically inferred. Unused source vertices are removed,
so the three-face case cannot rely on a hidden original corner.

| Missing faces | Boundary loops / edges | Maximum whole-plane distance | Reference triangles added | New reference vertices |
| --- | --- | ---: | ---: | ---: |
| One | 1 / 4 | 0 | 2 | 0 |
| Two adjacent | 1 / 6 | 0.942809 | 4 | 0 |
| Two opposite | 2 / 4+4 | 0 for each loop | 4 | 0 |
| Three meeting at a corner | 1 / 6 | 0.577350 | 6 | 1 |

All four reference closures pass the existing closed-manifold and exact
intersection audits while preserving source arrays. Four new test methods
cover these configurations and rotated/translated/scaled plane fits. **37/37
offline tests pass** with NumPy 2.1.3 and Triangle 20250106. This is not a Unity
test or evidence that an automatic feature-graph solver exists.

Reproduce from the repository root with the benchmark dependencies installed:

```powershell
python 'Tools~/RemeshCapBenchmark/box_structure_probe.py' --output '_results~/cap-structure/box.json'
python -m unittest discover -s 'Tools~/RemeshCapBenchmark' -v
```

The box probe now consumes the source-fan-aware extractor and reports P2 plane
hypotheses. Its restored faces still come from the known box reference, not a
Cap solver. Current plane results are recorded in [P2 results](CAP_RESEARCH.md#p2-whole-rim-and-contiguous-arc-plane-hypotheses).

### Milestones and exit criteria

| Milestone | Work | Required result |
| --- | --- | --- |
| P0 — architecture and reference fixtures | Map current stages and contracts; establish known box closures. | Completed by this change: plan, reproducible probe, 37 passing offline tests. |
| P1 — boundaries | Build virtual connectivity, face-fan-aware halfedge traversal and selected-domain coverage. | Exact coverage once per selected directed boundary; no cross-fan pairing; deterministic identities/refusals under seam splits, reversed winding and contour offsets. No Cap faces generated yet. |
| P2 — planes | Whole-contour fit, rank/tolerance checks and contiguous partial-plane hypotheses. | Single/opposite-face boxes select separate planar rims; adjacent-face box yields a supported two-plane hypothesis. Curved, collinear and noisy controls expose ambiguity. No destructive mesh edits. |
| P3 — feature graph | Finite two-plane edges, three-plane corners and patch closure. | Automatically reconstruct the two-/three-face box references, including the absent corner, under rotations/scales and uneven subdivisions. Constraints and winding survive float32. |
| P4 — local patches | Fixed-boundary triangulation, bounded interior refinement and feature-preserving fairing. | Complete preservation/coverage/topology/intersection checks pass; concave and nested planar cases keep valid domains. Ambiguous branches and occupied diagonals are refused explicitly. |
| P5 — private replay | Decode current failures; test hypotheses on the same source, opening intent and budgets. | Separate local Cap acceptance from global source readiness; capture every refusal and preexisting defect. Compare planar/3D/stitching methods without replacing reference data. |
| P6 — Unity integration | Separate support/donors, extend diagnostics, lifecycle and invalidation; keep Cap opt-in initially. | Actual EditMode tests for attributes, cancellation and cleanup; isolated native 64/128/256 Solve off/on, Trim and Simplify checks; bake miss/quality checks. |

P1 is implemented in the offline benchmark; results and limits are recorded in
[source-fan-aware boundary extraction](CAP_RESEARCH.md#p1-source-fan-aware-boundary-extraction). It replays
the private source as seven fan-consistent cycles, including a pinched cycle
requiring further domain resolution. Loop IDs are snapshot-bound; geometric
boundary coverage survives seam/winding/order changes, while IDs appropriately
change with the snapshot.

P2 is also implemented offline; [plane results](CAP_RESEARCH.md#p2-whole-rim-and-contiguous-arc-plane-hypotheses) record a
unique two-plane hypothesis for two adjacent missing box faces and two competing
three-plane hypotheses for the missing-corner case. The suite now passes 67/67
tests. P3 feature reconstruction is next: plane fits alone do not select a valid
missing surface. Starting at the triangulator would still skip unresolved patch
structure.

An [incremental transaction probe](CAP_RESEARCH.md#incremental-cap-transactions) now validates
supplied planar candidates and re-analyzes their remaining boundaries. Known
reference boxes close consistently in both two-face orders and all six
three-face orders; the full offline suite passes 79/79 tests. This establishes
the local gate and re-analysis contract, not the missing-feature solver or an
automatic branch/backtracking implementation. P3/P4 completion remains next.

The [Bridge reference probe](BRIDGE.md#why-two-rims-can-need-a-bridge-and-not-two-disks) adds a topological
counterexample and component/Euler/genus diagnostics; 86/86 offline tests now
pass. It supplies known reference strips and does not implement automatic rim
pairing or correspondence. P3/P4 must handle annular domains, cyclic matching
and topology intent alongside missing planar edges/corners.

[Generated Bridge and virtual growth](BRIDGE.md) now provide
a bounded monotone zipper for explicitly selected annular domains, unequal-rim
coverage, independent annulus/assembled topology audits and exact geometry gates.
Virtual signed averaged co-normal trajectories report self/partner convergence
as evidence. The suite passes 105/105 offline tests; generated torus strips and
the blocked-gap/box refusals are measured. This does not select closure type,
certify shape or implement automatic planar feature-graph completion.

### Integration and regression controls

The first managed planar disk integration (above) now adds
opt-in welded support before solid Voxelize, retained through Trim and fitted
Simplify. Original bake donors remain separate. Sandbag succeeds at 64/128;
256 is safely rejected for a remaining native defect. P6 is partial: automatic
rim selection, Bridge/compound reconstruction and broader real-model evidence
remain outstanding.

An [explicitly selected planar disk generator](CAP_RESEARCH.md#sandbagroundedcorner-the-selected-planar-disk) now
triangulates simple whole-rim candidates and checks them through the independent
incremental audit. On a real SandbagRoundedcorner capture, 45 generated floor
triangles preserve the source prefix and make all ten solid voxel trials at
resolutions 32–128 valid. The suite now has 114 passing tests. Compound feature
completion and closure-type selection remain outstanding; the narrower managed
disk integration is described above.

- Geometry preparation runs after existing small-part filtering. Keep the
  filtered original as the bake reference; attach accepted support per captured
  node. Evaluate the same hierarchy/capture granularity used by Remesh. Nearby
  renderers must not be bridged merely because their bounds overlap.
- `BoundingBox` already constructs a proxy, so it does not need source-hole
  filling. LOD0/Hull preparation and intentional open-shell behavior require
  explicit policies. Do not auto-seal shell mode or a vessel mouth.
- Add Cap options and algorithm revision to the Remesh invalidation contract.
  The current stage key includes settings and source instance ID, not a full
  geometry content hash. Diagnostic replay identity should include captured
  geometry, transforms, selected domains, tolerances and backend versions.
- Accepted support must remain available through Trim and geometric fitting.
  Test that both preserve closure; using original open geometry alone as their
  target is an identified risk, not an already reproduced regression.
- Preserve original bake/lightmap/color donors. Synthetic surfaces need a
  designated material/projection policy and independent missed-projection
  reporting. Never invent original UVs for the Cap by reusing arbitrary indices.
- Record original, prepared support and failed stage separately. Do not overload
  the existing v2 `source/raw/input` meanings: use a new explicitly versioned
  capture or an associated support artifact, with backward-compatible replay.
- Clear prepared support and temporary previews with the Remesh stage; retain
  current deferred disposal/cancellation behavior. Publish only completely
  validated candidates and report deliberate partial closure as partial.
- A local pass does not imply a closed solid. Global readiness additionally
  checks all required boundaries, source intersections, component orientation
  and volume policy. Native outputs still pass their existing strict guards.

The first acceptance target is correct boundary/feature interpretation on known
models, followed by geometric closure. Native voxel repair and bake quality
remain downstream evidence requirements, not consequences assumed from Cap.
