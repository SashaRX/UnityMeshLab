# Stair fix: revision A/B on Level_Plan

`Tools~/run-probe-stair-ab.ps1` compares the pinned main revision
`154c2b2db5133aa8c8ae8ca8074a5b145e5dc31f` with the package worktree containing the stair fix.
Both revisions enable **Rooms by structure**. This differs from the existing
`run-pr976-structure-ab.ps1`, whose comparison switches that feature off and on within one revision.

## First run the physical regressions

The synthetic runner needs only the package checkout and Unity, and never loads the game project:

```powershell
pwsh -File .\Tools~\run-probe-stair-tests.ps1 `
  -PackagePath (Get-Location).Path `
  -BaselineRef 154c2b2db5133aa8c8ae8ca8074a5b145e5dc31f `
  -UnityEditor 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' `
  -ArtifactsPath 'C:\UST' `
  -TimeoutSeconds 7200
```

It makes a small generated project with Test Framework 1.6.0 and Unity built-in modules. Its three runs are:

1. **A:** pinned baseline production code, with the two expanded staircase test files overlaid.
2. **B:** candidate production code with the identical staircase tests.
3. **B-Probe:** the entire `SashaRX.UnityMeshLab.Tests.Probe` filter on the candidate, including the earlier tests.

Each staircase run must execute **43 cases**: 39 physical flights, three isolation-threshold controls,
and one cleanup test. The 39 flights are the old 11 cases, the 12 combinations of four newly covered
angles and three step heights, and 16 phase/slab variants. The historical 16-case diagnostic had an
unpublished fourth variant per angle; this explicit new matrix does not claim to reproduce that exact selection.

The JSON comparison checks that held-out sample positions, sample kinds, geometry parameters, Unity
version and thresholds match between A and B. The original limits stay at **0.1 slab leak**, **0.5 heavy
leak**, and **0.9 m corner distance**. It exports the counts of probes, coverage and isolation probes,
ray counts, maximum leaks, points outside the hull, probes in solids, and calculation seconds per flight.
The 99 original sample positions are preserved; each new case also checks 18 slab-mouth points.

Baseline assertion failures remain evidence and do not stop the candidate runs. A baseline crash,
timeout, missing metric, skipped case, or incomplete suite does fail the comparison. Candidate assertion
failures fail it as well. `validation.json` records all three runs and must have `completed: true` before
calling this matrix verified. Actual physics/tetrahedral results require Unity; parsing or running a
launcher test double does not substitute for them.

## Run on Unity 6000.2.6f2

Run from the package checkout containing the patch, with PowerShell 7. Keep the source project stable
while it is copied; its open editor is never used. The source must target Unity **6000.2.6f2**.

```powershell
pwsh -File .\Tools~\run-probe-stair-ab.ps1 `
  -PackagePath (Get-Location).Path `
  -BaselineRef 154c2b2db5133aa8c8ae8ca8074a5b145e5dc31f `
  -SourceProject 'C:\LostInExtraction\fps-project' `
  -UnityEditor 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' `
  -ArtifactsPath 'C:\UAB' `
  -ExpectedRooms 9 `
  -TimeoutSeconds 7200
```

The baseline commit must already be present locally. The runner makes no network request and does not
change Git branches, commits, or remotes. If several scenes named `Level_Plan.unity` exist, supply the
actual project-relative `-ScenePath 'Assets/.../Level_Plan.unity'`.

`-ExpectedRooms 9` is a historical expectation, not a universal property of Level_Plan. The current
scene and project rules may discover another count. A mismatch stops before calculation and leaves
`A/discovered-rooms.json` and/or `B/discovered-rooms.json`. Review those identities and repeat with the
correct count. Supply an approved `-ExpectedInventory` JSON containing the `rooms` array to verify
the discovered rooms' exact object IDs, keys, and paths too. Both A/B revisions must discover identical
inventories. This count concerns structure-discovered rooms only; named rooms are included separately
without a hardcoded expected count, and their exact identities must also match between A and B.

Short output paths avoid the Windows path-length failure addressed by #982. The process timeout is
configurable, and the capture retains the 14,400-second NUnit ceiling; there is no 180-second default
test timeout. Each invocation owns a fresh directory and does not reuse old evidence.

## Evidence and scope

The output directory `C:\UAB\s-<id>` contains:

- `run-info.json`: pinned baseline, candidate HEAD, candidate status, tracked patch hash, package and
  source fingerprints, exact Unity target, and shared capture hash.
- `pa/`, `pb/`: package snapshots actually handed to the isolated runner. The candidate includes
  untracked code under the imported package trees. Only `ProbeStructureLevelPlanTests.cs` and its meta
  are shared from the candidate into the baseline; baseline production code is unchanged.
- `candidate-tracked.patch`: tracked candidate changes relative to its HEAD. The retained `pb/`
  snapshot also preserves untracked files; the patch alone does not include those files.
- `A/`, `B/`: NUnit `tests.xml`, `unity.log`, `metrics.json`, `discovered-rooms.json`,
  `selected-rooms.json`, `probe-report.txt`, and the resolved dependency lock. A failed A run does not suppress the B attempt.
- `comparison.json`: total and per-room probe counts and deltas, calculation seconds, player sample
  counts, uncovered points, coverage, and maximum geometric leak.
- `validation.json`: completion state and capture/input-integrity failures. A skipped, missing,
  partial, or failed capture cannot be reported as a successful A/B.

The source Assets, ProjectSettings, Packages, direct local package dependencies, and candidate package
trees are fingerprinted before and after. Unity opens disposable consumer copies only. Existing
LightProbeGroups and scene bytes are checked by the capture; no result is applied and no scene or
lighting bake is saved. The large game snapshot and disposable consumers are removed by default;
`-KeepInputSnapshot` retains the input and local dependency copies for diagnosis. Package snapshots
and measured evidence are retained in either case.

This capture exercises **both structure-discovered and already named rooms, plus the open-space
calculation**. The new wrapper opts into named rooms with `MESHLAB_STRUCTURE_INCLUDE_NAMED=1`, so stairs
in a named room such as `Area_0_01_Staircase` are not silently excluded. The existing PR976 feature
OFF/ON script keeps its original behavior unless that environment variable is explicitly supplied.
The capture retains its historical anchor-room checks. Each exported room identifies its `kind` as
`structure` or `named`; `selected-rooms.json` contains the entire measured room inventory.

`maxLeakA` and `maxLeakB` come from each revision's adaptive player samples. The capture exports every
player position, leak and inside-hull flag. `samePlayerPositions` reports whether the two revisions used
identical ordered positions in that room; when false, the maxima are diagnostics on different sample
sets. Even identical adaptive samples are not an independent held-out test and do not measure final baked
lighting. The physical `ProbeDiagonalStairTests` matrix remains the acceptance test for the stair
regression and keeps its original thresholds. A final visual A/B of baked lighting still needs a
separately authorized disposable scene/lighting workflow; this runner does not bake or apply probes.

Review both increases and decreases in per-room probe count. The wrapper imposes no invented scene
budget: the synthetic stair tests own their established budget/quality gates, and these files expose
the cost on the actual Level_Plan snapshot for review.
