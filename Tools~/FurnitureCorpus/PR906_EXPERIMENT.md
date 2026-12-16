# PR906: a reproducible furniture metric experiment

This is an experiment in `Tests/Editor/` and `Tools~/`, based on
`f818aac7dc2f1e01f61f4782517cd941c0d4ee3c`. It does not change the production
transfer, validator, reducer, native libraries, or game assets. The runner uses
the repository's existing `run-editmode-tests.ps1` and a disposable Unity project.
The required engine is **Unity 6000.2.6f2**, with its usual local activation.
The baseline above identifies the production implementation; `packageHead` in
each capture identifies the actual committed experiment checkout. These are
separate revisions once the experiment has been committed.

## What this experiment can establish

The question is whether fixed, non-neural rules can give useful error detection
on real furniture, with both sensitivity and false positives measured. The
44.2% versus 1.0% chair comparison and the 94.4% versus 58.2% stress sensitivity
in the PR are different synthetic populations. They are not a real-furniture
confusion matrix and cannot be combined into one.

The proposed run records all three populations separately:

1. Actual transfers on imported furniture LOD0 and generated kept/moved LODs.
2. Unchanged independently known reference UV2, including independent UV0 changes.
3. Deliberately corrupted reference UV2, with the injected faces identified.

Reviewed manual LODs form a fourth, separate topology cohort. They retain their
authored source atlas; the generated cohort uses the existing source preparation
with a requested packing resolution of 512. That preparation returns an actual
packed atlas side, which can differ from 512 because of internal oversampling.
The existing transfer and measurement continue to use that returned size; every
row records it as `atlasSide`. Generated rows are `prepared-packed-atlas`, while
manual rows are `frozen-authored-512`. Their `sourceAtlasMode` values and atlas
strata distinguish these pipelines.
No pooled result is evidence that the two preparation pipelines are equivalent.

## Rules fixed before the real capture

The analyzer includes the existing `lod0-match` check as a historical comparator.
For the three candidates it uses the exported per-face flags and verifies them
against the corresponding distances:

| Symbol | Check | Rule |
|---|---|---|
| O | `candidate:lod0-match-1-texel-gap` | nearest-point mismatch > 1 + 2 × nearest gap |
| F | `candidate:lod0-match-facing-gap` | facing-point mismatch > 1 + 2 × facing gap |
| R | `candidate:lod0-remainder-gap` | remainder > 1 + 2 × facing gap; the slide explains at most 1/128 of the atlas side (`SlideExplainsAtMost`, since the first real run) |

All distances are in lightmap texels. Missing reachable source surface remains
an alarm, represented by the existing finite sentinel in exported JSON. It is
not replaced by zero. The original facing normal dot (0.25), reach (1% of the
source diagonal), and gap factor (2) stay unchanged.

The comparison contains pairwise OR/AND, all-three OR/AND, and two-of-three
voting. These rules use only detector outputs; reference labels are never inputs
to a prediction. There is no threshold search, training, or fitted classifier.

`R <= F` holds for the distances in this implementation, and both checks use the
same facing gap. Consequently, `F OR R = F` and `F AND R = R` as binary decisions.
Reporting these equalities is a useful integrity check. These two combinations
cannot recover sensitivity and preserve remainder's false-positive rate at once.
O uses another surface match and another gap, so combinations involving O must
be measured rather than inferred from this relation.

The report also counts the eight O/F/R alarm patterns by true class. If the same
pattern has both aligned and wrong-region faces, no deterministic rule using
only those **three binary flags** can perfectly separate that capture. This is
an in-sample lower bound on mistakes, not a deployable oracle, a generalization
estimate, or proof that continuous geometric features cannot improve detection.

## Independent truth and exclusions

Use the existing reference convention:

| Reference disagreement per face | Accounting |
|---|---|
| At most 0.25 texel at every corner | Negative: contributes FP or TN |
| More than 1 texel at any corner | Positive: contributes TP or FN |
| More than 0.25 and at most 1 texel | Shifted: reported outside the binary matrix |
| Split reference or folded/degenerate reference | No usable reference: reported separately |

The face error is the farthest corner error against the independently retained
UV2. It is not the nearest-point metric being evaluated. Zero denominators are
`n/a`. An unavailable diagnostic is not a clean result. Transfer, reference, and
injected rows remain separate, including in macro summaries.

Generated LODs use retained vertex provenance. Moved LODs keep the existing
semantic choice: the retained vertex's UV2 is the reference, even when the
geometric projection onto LOD0 differs. The experiment does not decide whether
that convention is optimal for a final baked-lighting workflow.

### Artist-made LODs

An automatically projected reference would reward the detector for agreeing with
its own projection. Manual truth therefore requires explicit review of a frozen
source/target pair. Before setting `reviewed: true`, check all of these:

- The target really is an artist-made LOD (`manualLod: true`), and the mesh names
  resolve unambiguously in that FBX.
- Both imported UV2 channels refer to the **same lightmap atlas**, not two
  independently packed atlases. The atlas is interpreted at 512 × 512 pixels.
- The source and target mesh data are in the same local coordinate frame.
- The target UV2 is the correct, independently reviewed answer, with seams
  represented in its vertex topology. It has not been generated by the metric
  under evaluation.
- The manifest's file and imported-mesh hashes still match. Record the reviewer.

The target's frozen UV2 is withheld from the actual transfer input. The source
UV2 is not repacked for this cohort. Unreviewed pairs are skipped with a reason;
they never become aligned negatives. A reviewed but hash-mismatched or invalid
pair fails the capture. If the original LODs have unrelated atlases, prepare and
review a fixture copy separately; this runner does not rewrite the game assets.

`thinPanel` and `family` are explicit corpus annotations, not a guess based on
mesh names or one bounding-box dimension. Mark thin furniture boards, near
parallel surfaces, and relevant touching-board cases after inspecting the
fixture. `independentUv0` records that property on the original manual pair;
the stress scenarios also change UV0 independently of the frozen UV2.

## Controls and cost

Each generated/manual target and each applicable UV0 scenario receives an actual
transfer and unchanged-reference measurement. Baseline targets also receive the
existing named controls: small chart offsets, a single-corner shift, chart
reflection/collapse, out-of-bounds UV2, and chart overlap where applicable.

The generated `uv0-offset` scenario additionally tests a UV2 fault that follows
the UV0 slide while the independent reference stays fixed. It uses retained
donor provenance rather than inventing spatial correspondence. Manual targets
have no such donor indices and are not silently assigned artificial provenance.

Independent UV0 scenarios cover offset, anisotropic scaling, mirrored shells,
added/removed/moved seams and their combination. Seam removal/movement only
exists where an actual removable seam is present. An inapplicable scenario is
not fabricated as a passing no-op.

Per-face JSONL can be large. Start with a deliberately selected, separate fixture
directory containing the furniture families needed for this question, then run
the same frozen rules over the full intended corpus. Keep near-duplicate assets,
all LODs of one asset, and all its variants in the same evaluation group.

## Running on Windows

Requires PowerShell 7 (`pwsh`), Python 3.10 or newer, Git, and an activated Unity
6000.2.6f2. If no `-TemplateProject` is given, the wrapper creates a minimal
owned template using the existing repository's test dependencies. The unchanged
isolated runner copies it before Unity imports anything.

Use a separate clean checkout of PR906's branch
`claude/lod0-match-slide-remainder`, including the committed experiment. If
installing the accompanying patch instead, commit its test/tool changes locally
before running. The wrapper records the actual checkout SHA, requires the fixed
baseline to be its ancestor, and rejects production changes relative to that
baseline or uncommitted source changes. A shallow clone must include the baseline
commit. `-ExpectedHead <full-sha>` optionally pins the exact experiment commit.
Use a new output directory for each run. Example for a checkout at
`D:\Review\UnityMeshLab-PR906`:

The clean-source check includes ignored files inside copied source directories.
Use `python -B` for portable checks to avoid creating `__pycache__` there, or
remove those generated caches before the capture.

```powershell
$pkg = 'D:\Review\UnityMeshLab-PR906'
$corpus = 'D:\private-fixtures\Furniture'
$unity = 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe'
$head = (git -C $pkg rev-parse HEAD).Trim()

# Import byte copies and discover source/target names and hashes for review.
pwsh -NoProfile -File "$pkg\Tools~\run-pr906-furniture-metrics.ps1" `
  -Root $pkg -Corpus $corpus -UnityPath $unity -ExpectedHead $head `
  -Output 'D:\Review\PR906-inventory' -InventoryOnly

# Review the generated manifest; do not mark an unrelated atlas as a valid truth.
# Then record all candidates, controls and actual transfers.
pwsh -NoProfile -File "$pkg\Tools~\run-pr906-furniture-metrics.ps1" `
  -Root $pkg -Corpus $corpus -UnityPath $unity -ExpectedHead $head `
  -Output 'D:\Review\PR906-measurement' `
  -Manifest 'D:\Review\PR906-inventory\review-manifest.json'
```

Omitting `-Manifest` still runs the generated corpus experiment, but cannot
establish reviewed manual-LOD or annotated thin-panel coverage. The output
records that limitation. Reusing an output directory is rejected rather than
mixing two captures.
Inventory and measurement must use the same experiment commit. A manifest from
another `packageHead` is rejected; recreate and review the inventory after
changing the experiment code. The manifest and `validation.json` also record
the fixed `baselineHead` for provenance.

Both the process default and each corpus test have a four-hour cap. The process
cap includes editor startup/imports. Use `-TimeoutSeconds` to reduce the process
budget; values above four hours do not extend the NUnit test cap. Split a larger
fixture directory into explicit batches if necessary, keeping each model family
together for analysis.

## Interpreting the result

Read the actual-transfer matrices first, then the unchanged-reference false
positives, then injected-fault sensitivity. Inspect manual LODs, thin panels,
independent UV0 and moved vertices separately. A rule that succeeds on injected
chart shifts can still miss a real transfer fault that follows displaced UV0.

Face-weighted rates and model/group summaries answer different questions. Large
meshes must not dominate the conclusion about a new furniture family. The
initial real capture is an evaluation of frozen rules, not a training set with
random face splits. If thresholds or rule selection are later fitted to it,
reserve a different set of asset families before fitting and use it once for
the final comparison. Faces/LODs/variants from the same mesh are not independent
holdout examples.

Choose acceptable false-positive and false-negative budgets for the intended
workflow before that acceptance run. This bundle does not invent a project
acceptance criterion or certify an automatic fix. A completed capture verifies
measurement and source-byte preservation; it is not a clean-UV certificate.

A practical non-neural interpretation to evaluate is to retain the match alarm
and expose its residual and UV0 slide as separate reasons. Cases explained only
by slide can remain review candidates. Their acceptance requires independent
correspondence evidence; low remainder alone does not supply it.

## Local validation versus engine execution

The delivered report distinguishes:

- Python regression tests of face accounting, strict capture validation and
  logical combinations;
- PowerShell contract tests using a deliberately fake Unity process;
- C# compilation using the repository's reference-assembly compile checker;
- an actual Unity 6000.2.6f2 run and its real FBX capture.

The first three do not constitute the fourth. Real TP/FP/FN/TN values are only
reported when the engine/corpus capture actually exists. The wrapper preserves
XML, Unity log, JSONL, reports, and before/after input hashes for that review.
