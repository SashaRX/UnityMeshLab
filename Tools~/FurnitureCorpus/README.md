# Furniture transfer and packing corpus

Run `FurnitureCorpusTests.ComparePrivateFurnitureCorpus` in an isolated Unity
project that references the local package. It imports byte copies, compares all
matched `Name_LOD0` → `Name_LOD{N}` subassets in each FBX, and deletes the imports.
Original fixture bytes and prepared source/target snapshots must remain identical.
Missing LOD pairs are explicit exclusions; meshes in different FBX files are not
matched. `.fbx` extension matching is case-insensitive. The corpus limit is 256 files.

```powershell
$env:MESHLAB_FURNITURE_CORPUS = 'D:/private-fixtures/Furniture'
$env:MESHLAB_CORPUS_OUTPUT = 'D:/private-results/furniture-fresh.jsonl'
# Run the EditMode test above in the isolated project, or pass its name to Unity's -testFilter.
python Tools~/FurnitureCorpus/report.py D:/private-results/furniture-fresh.jsonl --out D:/private-results/furniture-report
python -m unittest discover -s Tools~/FurnitureCorpus -v
```

Use a fresh output filename outside the test project's Assets/Packages. Existing
reports are never overwritten by the test. Each row is flushed; a terminal marker,
matching file/pair/error counts and all nine measurements per pair are required for
the summary's `complete` flag. Errors and incomplete intersection scans remain
visible. A completed audit is **not** a clean-UV certification.

The portable report and analysis checks also run in `meta-check.yml` without private meshes,
Unity licensing or SLIM dependencies. The private corpus audit remains local.
An additional optional solver test rejects a closed low-stretch patch before the
probe threshold; it runs with the SLIM environment and is explicitly skipped without it.

The fixed experiment uses 512 resolution, square texture metric, symmetry off,
UV0 edge welding and triangle pre-optimization. It calls imported-asset preparation
and ordinary grouped transfer, **not** UI auto-tune, the complete Forward/Reverse
pipeline, multi-part shared-atlas packing, or an FBX export round trip.

For the same prepared inputs it compares:

- Default packing and grouped transfer.
- Packing without source reparameterization, then grouped transfer.
- Requested internal oversampling 8 instead of 4, then grouped transfer. Existing
  pack budgets still apply; the requested factor is not guaranteed to be achieved.
- On the default source only: UV0-nearest, surface-nearest and normal-filtered
  surface-nearest comparison implementations.

Every transfer uses the same final unit-square clamp. `rawOutOfBounds` records the
number of vertices outside before that clamp. The source scan uses packed UV2.
`geometryDegenerateFaces` counts exact zero-area stored 3D triangles independently
of `uvDegenerateFaces`. Both can apply to the same face. The existing quality
report's `degenerateFaces` remains its combined counter. The original audit found
that a nearly singular Jacobian computation could miss a zero stored UV area;
production quality checks now test that area before geometry-frame conversion.
Comparison retains both independent degeneracy counters for regression detection.

`uvTriangleAreaSum` is a sum with multiplicity, **not occupied atlas area** when
triangles overlap. `atlasSide` is the normalized pack raster size. Timings are
single samples, not a performance ranking; default source preparation time is
unavailable (`-1`), while alternative pack times exclude measurement. Geometry,
texture-space correctness and cross-LOD correspondence have no independent truth
labels here. A map can look undistorted while sampling the wrong source region.

The summary compares each model/LOD separately across invalid/degenerate faces,
overlap count/area, bounds and worst/mean anisotropy. It reports better, worse,
same, incomplete, invalid or tradeoff. Float comparisons use relative 1e-6
tolerance; integer defects must agree exactly. These comparisons are diagnostic,
not the production candidate acceptance rule. Source rows repeat for each target;
deduplicate `(model, source)` before claiming a count of unique source meshes.

To compare an algorithm change against an earlier capture, use the same corpus
and settings, then run:

```powershell
python Tools~/FurnitureCorpus/report.py after.jsonl --baseline before.jsonl --out comparison --require-no-regressions
```

Both captures must be complete with complete intersection scans, identical
model/LOD/variant inventories, input hashes, resolutions and schema versions.
The inventory and hash checks include excluded files and orphan LOD groups.
`baselineComparison` in `summary.json` records per-variant counts and every changed
model/LOD result. The optional gate exits with code 1 for any worse, tradeoff or
invalid comparison, preserving the report for inspection. Incompatible captures
retain an `invalid` comparison entry with the reason, alongside the current CSV.
Omitting the flag only
reports differences. Passing means no measured regression relative to the chosen
baseline; it does not certify a defect-free atlas or correct correspondence.

## Oversample analysis

On the full corpus, `oversample-8` improves 137 packed sources against `default`
(17 worse, 101 tradeoff), yet its grouped transfer splits 65 better / 61 worse /
129 tradeoff. Oversampling changes two things at once. The pack reports its
internal atlas (requested resolution × reached oversample), and grouped transfer
takes that size as the side of its texel tolerances (1.25 px out-of-bounds margin,
2.5 px bounds tolerance, the planar-recovery band). When the packs reach oversample 8
and 4, these are half as wide in UV space at 8 as at the default 4, although the
lightmap is 512 px in both; the reached factor is reported below.

To separate the pack from the transfer side, record with
`MESHLAB_CORPUS_OVERSAMPLE_ANALYSIS=1`. The `default` and `oversample-8` profiles
then add a `grouped-at-resolution` row: the same source transferred against the
requested resolution. Its `atlasSide` is that resolution. Grouped rows are also
traced: `sourceAtlasRecoveryAllowed` is the source-atlas recovery gate and
`cleanChartRecoveries` counts the target shells clean-chart recovery ran on (among
the first 10000, which the trace keeps). The gate also lets merged and overlap-group
candidate selection recover; that path is not counted. Traced times include the
trace. A capture with these rows has eleven measurements per pair, and `report.py`
then counts it complete only when every pair has both control rows; compare it only
with captures recorded the same way.

```powershell
$env:MESHLAB_CORPUS_OVERSAMPLE_ANALYSIS = '1'
# Run the corpus test as above, then:
python Tools~/FurnitureCorpus/report.py D:/private-results/oversample.jsonl --out D:/private-results/oversample-report
python Tools~/FurnitureCorpus/oversample.py D:/private-results/oversample.jsonl --out D:/private-results/oversample-report
```

`oversample.md` contains:
- verdicts for the packed source, the transfer at the internal side, the transfer at
  the requested resolution, and the side change alone at oversample 4 and at 8;
- per-metric better/worse/same counts and the most common tradeoff patterns;
- a table of how each pair's packed-source verdict carries through each transfer;
- a table of the recovery gate (closed/open at oversample 4 -> 8) and the clean-chart
  recovery count against each transfer verdict;
- the oversample each pack reached (`atlasSide / resolution` per source mesh), which
  shows where the pack budget lowered the requested factor.

It names no models and can be posted as a summary.

## Synthetic reference

The audit above has no truth labels: a map can look undistorted and still sample
the wrong part of LOD0. `SyntheticLodReferenceCorpusTests.MeasureChecksOnPrivateFurnitureCorpus`
measures the tool's checks against a reference instead. It reads only the `Name_LOD0`
meshes of each FBX, prepares each as the audit does (UV0 edge weld, triangle
pre-optimization, lightmap packed at 512) and transfers its UV2 onto:

- `lod0`: LOD0 itself, the control;
- `kept`: levels the LOD core reduces from it with the kept vertices left in place;
- `moved`: the same levels as LOD Gen makes them by default, kept vertices moved to
  hold the shape.

Levels are set apart by the error they may make (0.2, 0.5, 1 and 2 % of the
diagonal), since the LOD core takes a level as light as its error allows and a
ratio is only a ceiling. Every vertex of a level is a LOD0 vertex, so LOD0's UV2 at
that vertex is the reference; lightmap seams are kept, so a face does not join two
charts. In `moved` the reference is the UV2 LOD Gen itself gives the level, not a
point of LOD0's surface. A face is aligned when its farthest corner is within a
quarter of a texel of the reference, shifted up to one texel, in the wrong region
beyond that. Faces whose corners come from two LOD0 charts, or which are collapsed
or turned over in the reference, are counted apart and not measured.

Counted per face against that truth: the transfer validator (as one check and per
issue), a target shell that was not accepted, stretch past the auto-tune bound, and
the LOD0 match of the UV2 quality report (per face here; the tool reports its
worst). `candidate:lod0-match-1-texel` is the same projection read in texels: it is
not in the tool and is not counted among the existing checks.
`candidate:lod0-match-1-texel-gap` allows more on a face that lies off LOD0: one texel
plus twice the face's gap to LOD0 in texels of LOD0's lightmap there. It is a
candidate too. With per-face output each row also has `faceGapTexels`, so another
factor can be tried on a capture without a new run.

Two more candidates take that match apart (see `Documentation~/Dev/EXPERIMENTS.md`).
`candidate:lod0-match-facing-gap` reads it at the nearest LOD0 point that faces the
same way as the level's face, so a board's end is not matched against the board it
lies on. `candidate:lod0-remainder-gap` takes off the slide first: how far the
level's own texture (UV0) stands from LOD0's at that point, read through the LOD0
triangle's UV0 to UV2 map in lightmap texels. A lightmap that moved together with
the texture has a slide and no remainder; one that moved alone keeps the remainder.
The remainder misses a transfer that followed a displaced UV0, so read it next to
the match, not in its place. With per-face output each row also has
`faceFacingTexels`, `faceFacingGapTexels`, `faceSlideTexels` and
`faceRemainderTexels`.

```powershell
$env:MESHLAB_FURNITURE_CORPUS = 'D:/private-fixtures/Furniture'
$env:MESHLAB_SYNTHETIC_REFERENCE_OUTPUT = 'D:/private-results/synthetic-reference.jsonl'
# Optional: per-face error, truth and check flags in every row (large files).
$env:MESHLAB_SYNTHETIC_REFERENCE_FACES = '1'
# Run the EditMode test above in the isolated project, then:
python Tools~/FurnitureCorpus/synthetic_reference.py D:/private-results/synthetic-reference.jsonl --out D:/private-results/synthetic-reference
```

`synthetic_reference.md` names no models: faces per profile, then for each check how
many wrong-region, shifted and aligned faces it raised, and the share of wrong-region
faces no existing check raised. A check that raises most aligned faces says nothing
by catching the wrong ones, so read both columns. With no wrong-region faces in the
capture the shares are `n/a`: such a run says nothing about what the checks miss.
The 10 % stop rule it prints is the plan's proposal, not a decision. It uses only
baseline `kept`/`moved` transfer rows. Baseline levels keep LOD0's UV0 at every
vertex; a clean result there does not carry over to hand-made LODs.

The shapes in `SyntheticLodReferenceTests` run the same measure without the corpus.

### Independent UV0 and known UV2 defects

`SyntheticLodStressTests.MeasureStressMatrix` runs a public, deterministic matrix
without the private corpus. Its reference UV2 is frozen before any UV0 change.
It covers two separate lightmap charts, a valid mirrored reference chart, a UV0
seam inside a continuous lightmap chart, and a strip with a 4096:1 aspect ratio
whose UV2 scale matches the geometry. Box and sphere targets are also actually
reduced at 1 and 2 % error, with positions both kept and moved. An unavailable
native reducer is an explicit skipped row; it does not prevent the analytic
controls from running and does not establish coverage of reduced levels.

Every applicable baseline has independent variants:

| Scenario | Change to the target |
|---|---|
| `uv0-offset` | Non-integer translation of UV0. |
| `uv0-scale` | Different U/V scales about a fixed pivot. |
| `uv0-mirror-shells` | Alternate indexed UV0 shells reflected about their own centres. |
| `uv0-added-seams` | Duplicate face corners and offset alternate faces. |
| `uv0-removed-seams` | Actually join compatible vertex indices across a texture seam. |
| `uv0-moved-seams` | Join the old texture seam and split a different geometric partition. |
| `uv0-combined` | Per-face split, reflection, scale and translation together. |

Seam removal requires exact position, normal and reference-UV2 agreement; different
lightmap references remain separate. Removal/movement is omitted when not applicable,
rather than measuring an unchanged input under a new label. Splits and joins retain
per-corner reference values and an equivalent LOD0 donor. Source meshes, original
targets and reference buffers are not mutated.

Three `sampleKind` values are kept apart in schema 2:

- `transfer`: unmodified `GroupedShellTransfer` output, with the existing clamp.
- `reference`: a copy of the known correct UV2, evaluated without a transfer.
- `injected`: a copy of that reference with a named controlled fault. The faults
  are **not** clamped before validation. Offsets of 0.125 / 0.25 / 0.5 / 1 / 2
  texels calibrate both truth boundaries; other controls move one shared corner,
  mirror or collapse a chart, leave the atlas, or place one chart over another.
  Untouched charts remain negative controls. `faceInjected` records every affected
  face, including all faces incident on an edited shared vertex.

The harness calls both `TransferValidator.Validate` and the existing separate
`DetectUv2Overlaps`. Reference/injected rows have no transfer diagnostics:
`shell-status`, `validator:Stretched` (its source-shell median) and the auto-tune
score are unavailable. The other validator flags, geometric anisotropy and LOD0
match are recomputed on the submitted UV2. Without source-shell diagnostics,
overlap treats all intersecting shell pairs as different-source. It takes its pairs
from `UvAtlasDiagnostics.Measure`, large charts included (until 2026-12-24 a pair of
charts with over 500,000 face pairs was left out), and does not look within a shell;
its missed defects remain misses, not proof that geometry is clear.

The report separates the public `geometry` family as well as profile, scenario,
sample kind and injection. Private corpus rows use only `geometry=corpus` in this
dimension. For each check it reports `TP/FN/FP/TN`, sensitivity and false-positive
rate, with denominators limited to rows where that check was available:

- Positive: `wrongRegion` (> 1 texel); negative: `aligned` (≤ 0.25 texel).
- `shifted`, split-reference and folded-reference faces are counted separately.
- Zero denominators are `n/a`. Counts are summed before dividing; case percentages
  are not averaged. The existing-check union is calculated per face and excludes
  the candidate 1-texel LOD0 check.
- FPR concerns **reference-location agreement**. For example, an exactly inherited
  mirrored UV2 can correctly raise the validator's winding warning while being
  a false alarm for the question "does this face sample its reference?"

Run with Unity **6000.2.6f2** from the patched package checkout, using the existing
isolated-project runner. `TemplateProject` must be a disposable test template
with the Unity Test Framework installed. The runner copies it and the patched
package, enables the package's tests, checks the NUnit result, and cleans up only
its own generated project.

```powershell
$runDir = Join-Path $env:TEMP ('UnityMeshLab-PR868-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $runDir | Out-Null
$env:MESHLAB_SYNTHETIC_STRESS_OUTPUT = Join-Path $runDir 'stress.jsonl'
pwsh -NoProfile -File 'Tools~/run-editmode-tests.ps1' `
  -Root (Get-Location).Path `
  -TemplateProject 'D:/Unity/MeshLabTemplate' `
  -UnityPath 'C:/Program Files/Unity/Hub/Editor/6000.2.6f2/Editor/Unity.exe' `
  -Output (Join-Path $runDir 'tests') `
  -TestFilter 'SyntheticLodReferenceTests;SyntheticLodStressCasesTests;SyntheticLodStressTests'
if ($LASTEXITCODE -ne 0) { throw 'Synthetic reference tests failed; inspect tests.xml and unity.log.' }
python 'Tools~/FurnitureCorpus/synthetic_reference.py' `
  $env:MESHLAB_SYNTHETIC_STRESS_OUTPUT --out (Join-Path $runDir 'report')
```

The capture uses `CreateNew`: choose a fresh path for every run. Python unit tests
are independent of Unity:

```bash
python3 -m unittest discover -s Tools~/FurnitureCorpus -v
```

For the optional private corpus, additionally set
`MESHLAB_SYNTHETIC_REFERENCE_STRESS=1` before running
`SyntheticLodReferenceCorpusTests.MeasureChecksOnPrivateFurnitureCorpus` using the
same runner and the corpus/output variables above. This expands the real transfer
targets only; injected defects stay in the public calibration suite. No test writes
back to a source FBX or production scene.

## Optional SLIM control

Reuse the separately installed libigl/NumPy/SciPy/Matplotlib environment described
in `Tools~/SeamPlacementBenchmark/README.md`. No dependency is added to Unity.

```powershell
python Tools~/FurnitureCorpus/slim_probe.py private-capture.json --out fresh-slim-directory
```

Input JSON contains `positions` (`{x,y,z}`), `uv` (`{x,y}`), and flat `triangles`.
The existing `DiskSlim` control solves indexed edge-connected patches with worst
intrinsic stretch above 4 or singular UVs. Geometrically degenerate patches and
non-disk topology are reported separately. Healthy charts are recorded but not
solved. Per-patch buffers and an input SHA-256 are retained for inspection.

The solver starts from a convex-boundary embedding and evaluates checkpoints with
full triangle-intersection tests. The probe then separately checks Float32 rounding.
Its `validFloat32` comes from the existing diagnostic predicate and includes its
positive-area threshold. It does not certify final packing or subsequent transfer.
Splitting point-only junctions into independent patches can introduce additional
UV discontinuities. Do not apply these buffers directly to a production atlas.

Measured corpus findings and algorithm references are in
`Documentation~/Dev/Transfer/FURNITURE_RESEARCH.md`. Private geometry and generated
scoreboards stay outside the tracked package.
