# Transfer quality metrics: definitions and disagreements — 2026-10-21

Item F7 of the transfer analysis in PR #294. Forward transfer judges the same
UV layout several times, at different stages, with different definitions of
"out of bounds", "stretched", "collapsed" and "overlap", and in two different
geometric frames. A layout one stage accepts can be one the next stage rejects,
and the auto-tune score that picks the published attempt ignores some defects
entirely. This document lists the definitions, the decisions each one drives,
and concrete layouts the stages judge differently. It changes no code.

Status on 2026-12-23. Done, all on 2026-10-21, see `../EXPERIMENTS.md`: fix 1 (auto-tune judges stretch and bounds), disagreement 7 (zero-area 3D
faces start the seam trial) and fix 3: a re-projection by the safety net is judged by `ShellLayoutScore`. Refused there: writing a rejected shell's candidate
(PR #305) and an unjudged scan of small sources (PR #310). Open: fixes 2, 4, 5, 6 and 7. The tables describe `7aaecf9`.

Line numbers refer to main at `7aaecf9`. File prefixes: `GST` =
`Editor/GroupedShellTransfer.cs`, `UTW` = `Editor/Uv/UvTransferWorkflow.cs`,
`FSP` = `Editor/Uv/ForwardUvSeamPreparation.cs`, `UAD` =
`Editor/Geometry/UvAtlasDiagnostics.cs`, `TCQ` =
`Editor/Diagnostics/TransferCandidateQuality.cs`, `TUQ` =
`Editor/Diagnostics/TransferUvQuality.cs`, `ATS` = `Editor/Uv/AutoTuneScore.cs`.
Items marked UNVERIFIED follow from reading the code but were not reproduced.

Related: theme T3 ("absolute epsilons that don't scale") of [the audit of 2026-07-18](#multi-agent-audit-of-2026-07-18).

## The four judges

| Judge | Used by | Frame | Precision | Scope |
|---|---|---|---|---|
| `CountShellIssues` (GST:4723) | every legacy candidate choice in grouped transfer: transform vs interpolation, merged passes, `SelectBestCandidate`, the >50% reject gate | mesh local | float | one shell |
| `TransferCandidateQuality` (TCQ) | final-recovery trigger and acceptance, final shell status | mesh local | double, but `issues` comes from `CountShellIssues` | one shell, overlap scan with a budget of 2M comparisons or 64 a face |
| `TransferUvQuality` (TUQ) | workflow: donor-seam trial trigger and acceptance, auto-tune input, benchmarks | rendered (`ctx.PreviewMatrix`, the TRS chain to the LODGroup root) | double | whole mesh, 2M-comparison overlap scan |
| `AutoTuneScore` (ATS) | picks the published auto-tune attempt and stops the search when `Perfect` | from TUQ | — | all targets |

`UvAtlasDiagnostics` (UAD) is the shared overlap kernel and also counts
out-of-bounds, degenerate and invalid faces for TUQ and the source-atlas gate.

## Out of bounds

| Location | Condition | Decision |
|---|---|---|
| UAD:84 | finite and outside [-1e-4, 1.0001] | TUQ `outOfBoundsVertices`; source-atlas gate |
| GST:2216-2221 | source atlas has any OOB vertex (or overlap, degenerate, invalid face, incomplete scan) | `sourceAtlasRecoveryAllowed = false`: TCQ final recovery is off for every shell of the mesh. Planar recovery does not read this flag |
| TCQ:46-48 | non-finite or outside [0, 1], no epsilon | `Improves` requires no more OOB vertices than the other layout; not part of `NeedsRecovery` or of the final status |
| GST:1071 `uv2OobMargin` | source shell UV2 AABB ± 1.25 px of min(W, H), 0.005 when the atlas size is unknown | merged-shell coherence fix; transform candidate clamped and charged one issue per OOB vertex |
| GST:1072 `uv2BoundsTolerance` | [0, 1] ± 2.5 px of min(W, H), 0.01 when unknown | partition and full transform candidates rejected |
| GST merged safety net (after the shell loop) | source shell UV2 AABB ± 20% of its size | outlier vertices re-projected through UV0, no acceptance check |
| GST overlap composite and 3D reprojection | ± 50% and ± 30% of the source AABB, 2× its area or diagonal | composite rejected or face replaced |
| ForwardUvSurfaceProjection.cs:85 | no OOB vertex in the whole candidate mesh | surface recovery candidate refused |
| UTW publication clamp, XatlasRepack | strict [0, 1] | always clamped; past half a texel of the atlas side a warning (faces squashed); TUQ re-measured only for auto-tune |
| UTW own-UV2 source (Repack off) | [0, 1] ± half a texel of the side Repack would pack it at | Transfer refused |
| `Editor/TransferValidator.cs`:251 | ± 0.01 | diagnostics overlay only |

Grouped transfer divides its pixel margins by min(W, H); planar recovery and
seam preparation divide by max(W, H).

## Stretch

Three implementations compute the same quantity, σmax/σmin of the 3D → UV
Jacobian: `GroupedShellTransfer.TriangleStretch` (float, local positions),
TUQ `JacobianAnisotropy` (double, scale-normalised, rendered frame) and
`ReverseUvTransfer.TriangleAnisotropy` (double, explicit frame).

| Location | Threshold | Frame | Decision |
|---|---|---|---|
| GST:4744-4745 | > 10,000 counts as an issue | local | every legacy choice and the reject gate |
| TCQ:33, 77 | `stretchedFaces` if > 4; `NeedsRecovery` if worst > 4 | local | final recovery trigger |
| TCQ:67-74 | worst and area-weighted may grow ≤ 1%; improvement needs < 0.99× | local | final recovery acceptance |
| GST:3966 | status issues = max(issues, stretched(> 4) + invalid) | local | Accepted / Degraded / Poor |
| TUQ:63 | `stretchedFaces` if > 1.25 | rendered | benchmarks only |
| UTW:2520 | worst > 4 (or overlap pairs, or degenerate faces) | rendered | starts the donor-seam trial |
| UTW:2539-2552 | worst ≤ 4 with no defects, or `MetricFits` plus a 1% area-weighted gain | rendered | accepts the prepared mesh |
| FSP:239-241 | donor face kept if anisotropy ≤ 4 | rendered, but the **target's** frame applied to source faces | donor filter |
| ATS | no stretch term | — | — |

## Collapsed, degenerate and invalid faces

| Location | Definition | Decision |
|---|---|---|
| GST:4739 | missing vertex, or \|2A\| < 1e-10 in UV (absolute) | issue |
| GST:4745 | NaN or infinite UVs fail both comparisons and are **not** counted | — |
| TCQ:25-31 | invalid = missing or non-finite UV; zero 3D area skips the stretch term | recovery |
| TUQ:49-60 | degenerate = zero 3D length or area in the rendered frame, or an exactly singular Jacobian; invalid = non-finite | trigger, acceptance, auto-tune |
| UAD:101 | degenerate = UV area ≤ 1e-16 (skipped by the overlap scan) | source-atlas gate, exact-family gates |
| ATS:58 | collapsed = invalid + max(0, degenerate − zero-3D-area faces) | auto-tune rank 3 |
| ReverseUvInputs.cs:68 | faces with exactly zero local area are removed from seam-prepared meshes | changes published topology |

## Overlap

The kernel (UAD:199) counts a pair when the clipped intersection area exceeds
max(1e-16, 1e-8 × the smaller triangle). `pairAreaSum` adds pair areas; it is
not a union.

| Location | Scope and budget | Decision |
|---|---|---|
| TUQ:33-35 | whole mesh, 2M | trigger, acceptance, auto-tune |
| TCQ:54-59 | own shell only, 2M or 64 a face | recovery; an incomplete scan blocks `Improves` |
| GST:3967 | own shell; pairs or an incomplete scan add one issue | status |
| GST:2216-2221 | whole source atlas, 2M or 64 a face | recovery gate |
| GST candidate AABB checks | UV2 bounding boxes, not triangles | merged and transform candidates rejected |
| GST force3D report (after the safety net) | force3D shell AABB against other shells' AABBs | `shellsOverlapFixed`; auto-tune `Perfect` requires 0 |
| PlanarTransferRecovery, FSP, ForwardUvRejectedCuts | whole mesh, 2M; any new contact or an incomplete scan reverts | recovery |

## Frames

- **Local positions:** all of `GroupedShellTransfer`, TCQ,
  `DescribeForwardProjection`, `PlanarTransferRecovery` (despite its
  "planar-world" trace label), the exact-family projection and
  `TransferValidator`.
- **Rendered frame:** TUQ in the workflow, the auto-tune zero-area count, and
  the seam preparation metrics.

## Disagreements

1. **Finite stretch is invisible to grouped transfer and auto-tune.** A shell
   with one face at 50:1 (or 1e6:1) has no issue below 10,000:1, so every
   legacy choice treats it as clean. Its final status (TCQ, > 4) is Degraded,
   the workflow (TUQ worst > 4) starts the seam trial, and auto-tune has no
   stretch term, so it can call the attempt `Perfect` and stop the search.
2. **Tiny well-shaped UV triangles count as collapsed.** Legs of about 5e-6 UV
   give \|2A\| < 1e-10: an issue for grouped transfer, so a merged shell made of
   them can be rejected. TUQ normalises the Jacobian (anisotropy ≈ 1) and UAD
   needs area ≤ 1e-16, so the workflow and auto-tune see a clean layout. The
   absolute threshold depends on atlas scale, not on shape.
3. **Local versus rendered frame.** With a renderer scale of (1, 1, 6), a face
   in the XZ plane with isotropic local UVs is Accepted by grouped transfer
   (anisotropy 1) and starts the seam trial in the workflow (6 > 4). Final
   recovery can also replace a layout that is isotropic when rendered with one
   that is isotropic only locally.
4. **Per-shell versus whole-atlas overlap.** Two target shells that share a
   source are each clean in their own scan and both Accepted, while the
   whole-mesh scan reports the pairs, starts the trial and charges auto-tune.
5. **Bounding boxes versus triangles.** An L-shaped force3D shell whose box
   meets a neighbour's box without any triangle overlap increments
   `shellsOverlapFixed`, so auto-tune can never be `Perfect`, although TUQ
   finds no overlap. The same box tests reject valid merged and transform
   candidates.
6. **Out-of-bounds tolerances.** A vertex at 1.00005 counts for TCQ but not for
   UAD or TUQ. A vertex at 1.001 in a 1024 atlas passes grouped transfer's
   2.5 px tolerance, counts in TUQ, is ignored by the trial trigger and by
   auto-tune, and makes surface recovery refuse every candidate for that mesh
   (it requires zero OOB vertices in the whole mesh, including faces it does
   not replace). A source vertex at 1.0002 turns final recovery off for the
   whole mesh while planar recovery still runs.
7. **Zero-area 3D faces.** *(Done 2026-10-21: the trial's trigger subtracts them,
   `UvTransferWorkflow.NeedsDonorSeamTrial`.)* TUQ counts them as degenerate, so the trigger at
   UTW:2520 starts the seam trial for a mesh whose UVs are perfect; auto-tune
   subtracts them. Seam preparation removes exactly zero-area faces, so the
   prepared mesh can reach zero degenerate faces and be accepted for the
   deletion alone (UNVERIFIED end to end). This is the zero-area case of F5.
8. **Scan budgets.** *(Done 2026-12-23: the scans of a shell and of the source atlas
   take 2M comparisons or 64 a face, `GroupedShellTransfer.OverlapScanBudget`; a clean
   layout needs about ten a face.)* A shell large enough to exhaust its 200k-comparison scan
   gets one issue and a Degraded status while the 2M whole-mesh scan is
   complete and clean. The trial trigger ignores an incomplete scan; auto-tune
   ranks incomplete scans second.
9. **Unknown atlas size.** Planar recovery uses zero tolerance (exact
   coverage), seam preparation a 16 px floor, grouped transfer fixed UV
   fallbacks of 0.005 and 0.01.
10. **Non-finite UVs** are not issues for grouped transfer (comparisons with
    NaN are false), so the issue-only choices cannot see them; TCQ and TUQ
    count them as invalid.
11. **One name, two thresholds:** `stretchedFaces` means > 1.25 in TUQ
    (benchmarks, Reverse audit) and > 4 in TCQ (shell status).
12. **Rejected shells.** A merged shell the reject gate leaves at (0,0) keeps
    its merged method, so the AABB safety net still re-projects it vertex by
    vertex when its source has a UV0 BVH and the origin lies outside the
    allowance. Its status stays `Rejected`, auto-tune counts it as unwritten,
    and no stage measures the layout it actually has (PR #310, PR #305).
13. **Donor frame.** Seam preparation filters donor (source) faces by
    anisotropy in the target renderer's frame (FSP:239-241). This is wrong
    when the source and target renderers have different transforms
    (UNVERIFIED in practice).

## Proposed order of fixes

Each item changes which layout wins, so each is its own PR gated by the
furniture corpus (`report.py --baseline … --require-no-regressions`).

1. **Auto-tune stretch and OOB terms** (1, 6). *(Done 2026-10-21, `AutoTuneScore`.)* Auto-tune publishes the result;
   a worst-anisotropy and an OOB term after collapsed faces would stop it from
   calling a stretched or out-of-bounds attempt perfect.
2. **Relative collapse in `CountShellIssues`** (2, 10). Count a face as
   collapsed by its Jacobian (as TUQ does) instead of an absolute UV area, and
   count non-finite UVs. This moves the reject gate, so it follows the
   rejected-shell decision.
3. **Rejected shells and the safety net** (12). Decide whether the net may
   touch rejected shells; measure first how many it re-projects (queued in
   PR #294).
4. **One OOB predicate** (6, 9). A single helper with one epsilon for "inside
   the unit square", and surface recovery judging only the faces it replaces.
5. **Exact overlap for `shellsOverlapFixed`** (5). Reuse the triangle kernel
   instead of bounding boxes for the auto-tune counter.
6. **Frame** (3, 13). Pass the rendered frame into grouped transfer's
   quality measures, and use the source renderer's frame for donor faces.
7. **Names** (11). Rename TUQ's `stretchedFaces` to make the 1.25 threshold
   explicit. It is serialised in benchmark rows, so reports change too.

## Multi-agent audit of 2026-07-18

Status: a partial audit of both transfer generations, kept for what is still in the code. Most findings were fixed on 2026-08-06 (PRs #156, #183, #171, #186, #128, #180). Still there on 2026-12-23: the `groupId` gate on both paths of `SymmetrySplitShells.NearestShell` (a shell it refuses has been looked at on its own since 2026-12-24), the absolute `1e-10` area in `CountShellIssues` (`GroupedShellTransfer.cs:5288`), and in `HierarchicalRepack` the `0.35` UV-bbox cap (`GenerateProxySamples`), stage D voting without a normal gate (a thin panel's two sides mix), the floor of 3 samples per face, and a mesh without UV0 that never falls from `ProxyMode.Clean` to Auto; and `BboxOverlapRatio` giving 0 for a degenerate box. Check any other finding against the code before taking it as fixed. Line numbers below are those of 2026-07-18.

> Multi-agent audit of BOTH transfer generations. 4 of 9 subsystem
> reviewers completed (classic core, classic repack, SymSplit,
> hierarchical-early) before the run hit the monthly spend limit; the
> adversarial **verification pass never ran**, so every finding below is
> reviewer-proposed, not confirmed — EXCEPT the ones marked ✅ VERIFIED,
> which were spot-checked directly against the code afterwards.
>
> Not audited (finders never ran): orchestration
> (`LightmapTransferTool.cs` full flow), native contract (`XatlasNative.cs`
> call sites), support math (`ArapParameterization`/`CoverageSplitSolver`/
> BVH numerical stability), docs-drift, and `HierarchicalRepack.cs`
> lines 2300-3750 (Stage E1/E2/**E3 just written**/F). Those remain open.

### Cross-cutting themes (present in BOTH pipelines)

These are the systemic classes — the "common problems" — not one-off bugs.

#### T1. Silent zero-UV2 fallbacks reported as success ⚠️ the biggest theme
A failed/aborted/unplaceable shell keeps its allocated `uv2 = (0,0)`
(the atlas origin) and the calling code's only failure signal is
`uv2 == null`. A non-null but all-zero array passes as a valid result,
so the whole shell/LOD bakes into a single texel with no warning.
- `GroupedShellTransfer.cs:931` (+1039/1219/1425/1937) — **✅ VERIFIED**:
  `result.uv2` allocated at :897, every cancel checkpoint does
  `return result` with the zeroed array; caller checks only `uv2 == null`.
  Cancel mid-transfer silently ships a single-texel LOD.
- `GroupedShellTransfer.cs:1361` — unmatched/rejected shells keep
  `(0,0)`; `shellsUnmatched` never assigned (benchmark always reports 0).
- `GroupedShellTransfer.cs:4748` — legacy public `Transfer` overload
  returns all-zero result with no error.
- `XatlasRepack.cs:1723` — fully-orphaned shells collapse to `(0,0)`;
  the orphan branch counts no-op snaps as "fixed".
- `HierarchicalRepack.cs` BuildCascadedUv2 — same shape; the
  2026-07-18 commit at least now emits a Warn + counts `unplacedFaces`
  instead of dropping faces, but still parks them at `(0,0)`.

#### T2. The same "deepest / proxy LOD" and "which renderer" computed 4-5 ways
- `HierarchicalRepack.cs` **✅ VERIFIED**: five `deepest`-pickers with
  **three different validity criteria** — `:569` uses the prebuilt
  `meshes[]` (first *valid* renderer, may be `rs[1]`), `:1649` and
  `:1921` test only `rs[0] == null`, `:2034` and `:2136` test
  `rs[0] + MeshFilter?.sharedMesh`. On a LODGroup whose `rs[0]` is null
  but `rs[1]` valid, `Build()`'s `meshDiag`/seed reference and Stage C/D's
  processed LOD disagree — the cascade seeds from a different LOD than the
  one that set the reference scale.
- Every stage independently re-picks `renderers[0]` and re-warns on
  multi-renderer LODs — multi-mesh-per-LOD is unsupported but the choice
  is made inconsistently across stages.
- Classic side has the analogue: source-mesh selection by `meshGroupKey`
  in the orchestrator vs. raw shell indices inside the transfer.

#### T3. Absolute epsilons / thresholds that don't scale with mesh size
`../EXPERIMENTS.md` limitation #3 ("пороги не масштабируются") is alive in
many concrete places:
- `GroupedShellTransfer.cs:367` — 3D match gate `max(10% diag, 0.03)`
  mixes an absolute world-unit floor with squared-vs-linear distances;
  breaks on meshes far from ~1m scale.
- `GroupedShellTransfer.cs:4150` — `CountShellIssues` uses absolute
  `1e-10` area epsilon and is blind to fold-overs → folded/collapsed
  candidates score 0 issues and are **Accepted**.
- `HierarchicalRepack.cs:776` — canonical-vertex weld uses absolute
  `1e-5` floor with no neighbour-cell probe → shell partitions become
  position- and scale-dependent (non-deterministic across placements).
- `HierarchicalRepack.cs:1802` — Stage-2 sample UV-bbox cap `0.35`
  (absolute) silently drops all samples on legitimately large charts.
- `SymmetrySplitShells.cs:861` — "adaptive" `posFar` degrades to a fixed
  `0.125` floor because `DetectFoldCount`/`HasUv0Overlap` are called with
  `mesh = null`, inconsistent with the binary stage.

#### T4. Brute-force O(N²)/O(N³) with existing BVHs left unused
- `GroupedShellTransfer.cs:481` — **FindBestSourceShell** re-ranks & sorts
  ALL source shells every call, no cache (documented O(N³), still true).
- `GroupedShellTransfer.cs:2059` — Phase-3 face-voting pre-pass is
  O(targetFaces × Σ group source faces) with per-pair centroid+cross,
  despite `shellBvh3D` already existing. Freezes on Carousel-class groups.
- `SymmetrySplitShells.cs:766` — degenerate/constant-UV0 shell collapses
  the spatial hash to one bucket → O(F²) hang + bogus binary split.
- `SymmetrySplitShells.cs:1345` — `SplitWithParams` copies
  `mesh.vertices`/`normals` per prescribed param → O(P·S·V).
- `HierarchicalRepack.cs:1195` — Stage-3 projection is O(samples × faces)
  brute force with a 3-samples-per-face floor; freezes on 100k-face LODs.

#### T5. Stale counts / struct-copy hazards after post-passes
- `GroupedShellTransfer.cs:3366` — post-transfer 20% AABB safety net
  re-projects merged-shell vertices per-vertex, contradicting the
  composite path's 2×/30%/50% allowances, with **no re-count** of
  `targetShellIssues` (classification at :3487 uses stale counts) and no
  composite-contract re-check. Yanks legitimately voted vertices back.
- `HierarchicalRepack.cs` E3 (just written) — `StageEMetrics` is a
  struct; mutations after `r.stageEMetrics[li] = m` are lost unless
  written back. **Needs review** (hier-late finder never ran).

### Classic-pipeline-specific

- **CRITICAL (proposed)** `SymmetrySplitShells.cs:385` — **✅ VERIFIED
  present**: the descriptor-distance *fallback* still hard-filters
  `p.sourceGroupId != 0 && descriptor.groupId != p.sourceGroupId`. The
  fallback exists to be lenient when the exact-signature match fails, but
  the groupId gate makes it drop prescribed splits whenever a target LOD's
  shell carries a different groupId than the source. Same gate on the
  primary path (:365) — so a groupId mismatch across LODs loses the split
  on both paths. Severity depends on how often groupId diverges per LOD.
- `GroupedShellTransfer.cs:387` — cross-LOD hints store only a raw
  `sourceShellIndex`, validated only against `srcShellCount`. With 2+ mesh
  entries per LOD, `accumulatedMatchHints` is cleared per target and
  `accumulatedOverlapHints` grows across all targets/LODs → target B gets
  target A's hints as indices into the wrong source mesh; hint-matched
  shells win dedup priority and evict correct claimants.
- `GroupedShellTransfer.cs:1987` — fragment-merged per-face-voting branch
  is gated on `srcShellOverlapMembers[chosenSrc] != null`, but
  `MergeFragmentShells` only merges sources with **zero** UV0-bbox overlap
  → the gate is always false for fragment-merged shells → the composite
  voting is dead code → near-tiling fragments get identical (duplicate)
  UV2. (The exact duplicate-lightmap defect the comments claim to prevent.)
- `XatlasRepack.cs:1495` — **✅ VERIFIED store**: `atlasWidth/Height` are
  set from `xatlasGetAtlasWidth/Height`; with `internalOversample = 4`
  (default per the 2026-05-13 experiment) these are the oversampled dims.
  If transfer tolerances scale as `pixels / min(atlasW,atlasH)`, the
  margins shrink by the oversample factor. **Confirm** the tolerance
  consumer to rate severity.
- `XatlasRepack.cs:782` — heuristic cost budget can refuse to pack
  realistic assets at default oversample and report it as "cancelled".
- `LightmapTransferTool.cs:2652` — `ctx.HasRepack = true` even when every
  mesh failed to repack; failed entries keep a stale `repackedMesh`.
- `TexelDensityNormalizer.cs:126` — coverage budget makes the density
  target absolute; the `[0.1, 10]` scale clamp destroys density uniformity
  on tiled or miniature UV0.
- `XatlasRepack.cs:543` — `PostPackDensityCorrection` is default-ON in the
  tool despite an "experimental, default false" contract; computes the
  shrink pivot over orphan+conflict verts → translates shells into
  neighbours.
- `SymmetrySplitShells.cs:641` — `ApplyBinarySplit`/`ApplyNFoldSplit`
  rebuild via `mesh.Clear()` and silently destroy blend shapes and
  >4-bone skin weights.
- `SymmetrySplitShells.cs:798` — binary split fires on a **single** vote,
  no vote-count/ratio gate (asymmetric with the N-fold gate).
- `UvShellExtractor.cs:319` — `BboxOverlapRatio` returns 0 for degenerate
  (zero-area/width) shell bboxes → stacked degenerate shells never join
  overlap groups.

### Hierarchical-cascade-specific

- `HierarchicalRepack.cs:2167` — a null/meshless middle LOD makes
  `CascadeGroupShells` `continue` past that transition, **breaking the
  cascade chain**: LODs above the gap can't match through it, so their
  domains disconnect from the deepest LOD's groups (the exact symptom —
  all-zero vs. disconnected-domains — is **unverified**; the chain break
  is real by construction).
- `HierarchicalRepack.cs:2157` — Stage D vote has **no normal/orientation
  gate** and its distance threshold scales with the whole-mesh diagonal →
  thin double-sided geometry (both faces within `overlayDistNorm×diag`)
  gets cross-side vote contamination. Front/back of a thin panel merge
  into one lighting domain.
- `HierarchicalRepack.cs:2206` — the min-3-samples-per-face floor makes
  the Stage D vote **face-count-weighted, not area-weighted**; a shell
  that is many tiny faces outvotes a shell that is few large faces.
- `HierarchicalRepack.cs:1626` — a UV0-less mesh produces the Auto proxy
  variant but the default `ProxyMode.Clean` never auto-selects it, so
  Stage 2/3 silently no-op (empty cascade, no error).
- `HierarchicalRepack.cs:1003` — `MergeAdjacentShells` adjacency misses
  shell pairs sharing an edge used by 3+ shells (non-manifold edges).

### Recommended triage order

1. **T1 silent-zero-UV2** — turn every `(0,0)` fallback into an explicit
   `success=false`/warn so nothing corrupt is ever applied. One shared
   result flag across both pipelines. Highest safety-per-effort.
2. **SymmetrySplitShells.cs:385/365 groupId gate** — confirm how often
   groupId diverges per-LOD; if ever, the fallback must not hard-filter.
3. **T2 deepest-picker unification** — one `PickDeepest(lods)` helper,
   one renderer-selection helper, called everywhere.
4. Run the **missing 4 finders + verification pass** when budget allows —
   orchestration error-recovery/leaks, native create/destroy pairing,
   PCA/NaN stability, and the freshly-written Stage E3 (never compiled).
