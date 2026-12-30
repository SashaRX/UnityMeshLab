# Collision preview validation — Unity 6000.7.1f1

Prepared for PR #1076 at `5cbee54ac7aa24b5d2faad473299c61351269d15`, with the local audit patch.
Status: **not run in Unity**. Source guards are not an EditMode or native-plugin result.

## Environment and evidence

Use Windows with activated Unity **6000.7.1f1**, a separate template created/opened by that version, and a checkout of
the audited revision plus the patch. Keep the existing 6000.2.6f2 CI template and repository variables unchanged.
Record editor version from `unity.log`, package revision/diff, Windows version, GPU/driver, native-library hashes,
FBX Exporter/Test Framework versions, import-worker mode and graphics API. First run Direct3D 11; do not pass
`-nographics` or combine `-quit` with `-runTests`. The package's runner already applies these rules.

The licence-free compile uses old reference assemblies/shims and does not compile the Unity 6.4+ ID branch.
Only the actual 6000.7.1f1 run validates that branch, editor API overloads and native/managed interaction.

## Targeted and complete runs

Example paths below are setup choices, not evidence that this editor or template is installed:

```powershell
$repo = (Get-Location).Path
$unity = 'C:\Program Files\Unity\Hub\Editor\6000.7.1f1\Editor\Unity.exe'
$template = 'D:\Unity\MeshLab-6000.7.1f1-template'
$output = 'D:\Temp\MeshLab-1076-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
$filter = '^SashaRX\.MeshLab\.Tests\.(?:CollisionGenerateJobTests|CollisionOpenRepairTests|CollisionShapesTests|CollisionHullBudgetTests|LodLivePreviewTests|LodScenePromptTests|KeepQuadsTabsTests|MeshAccessTests|SessionIdsTests)(?!\w)'
if (!(Test-Path -LiteralPath $unity)) { throw 'Install/activate the requested editor first' }
if (!(Select-String -LiteralPath "$template\ProjectSettings\ProjectVersion.txt" -Pattern '^m_EditorVersion: 6000\.7\.1f1$')) {
    throw 'Use a separate 6000.7.1f1 template'
}
1..3 | ForEach-Object {
    pwsh -File .\Tools~\run-editmode-tests.ps1 -Root $repo -TemplateProject $template `
        -UnityPath $unity -Output "$output\targeted-$_" -TestFilter $filter
    if ($LASTEXITCODE -ne 0) { throw "Targeted run $_ failed; preserve its evidence" }
    if (!(Select-String -LiteralPath "$output\targeted-$_\unity.log" -Pattern 'Initialize engine version: 6000\.7\.1f1')) {
        throw 'The log does not confirm the requested Unity version'
    }
}
pwsh -File .\Tools~\run-editmode-tests.ps1 -Root $repo -TemplateProject $template `
    -UnityPath $unity -Output "$output\full-suite"
if ($LASTEXITCODE -ne 0) { throw 'Full suite failed; inspect XML and editor log' }
```

The runner creates disposable projects, leaving the template and checkout intact. Inspect XML for actual case counts,
ignored/inconclusive cases and fixture coverage. A fixture absent because FBX Exporter is missing is **not tested**.
Run with the production FBX package installed, then compile/import once without it. Do not reinterpret a native-library
skip as a pass. Retain every attempt separately; do not overwrite the first failure with the retry.

For a four-shard run, keep the matrix emitted by
`python Tools~/editmode_shards.py plan --shards 4 --weights Tools~/editmode-shard-weights.txt`, run each emitted filter
on this editor in a separate output directory, then use `verify --matrix ... --results-root ...` as in EDITMODE_CI.md.
The new scene-prompt fixture falls into the unlisted-fixture shard automatically.

## Interactive matrix

| Case | Action | Required observation |
|---|---|---|
| Same stamp | On a disposable working mesh, move vertices or replace same-count indices; restore bounds and do not SetDirty. Keep the plan unchanged. Refresh the model or toggle Live Preview. | Old preview retires; fresh geometry is read; only changed parts rebuild. Without any notification, automatic detection is not promised. |
| Generate | Generate during the preview's read and worker phases, and immediately after the same-stamp edit. | Snapshot is read again; saved-result geometry matches it; old cached arrays cannot feed the next preview. |
| Mesh Undo/Redo | Register a complete mesh Undo, edit, refresh, then Undo and Redo repeatedly. | Actual vertex/index values and preview agree after each rebuild. No stale worker publication. |
| Plan Undo/Redo | Change one row's method, tolerance, grouping and budget; Undo/Redo. | Plan changes rebuild affected parts; unchanged mesh arrays remain reused. |
| LOD | Source LOD0 with a plan using LOD1; transform, edit and replace LOD1; switch source level and model. | Correct level and renderer frame; no LOD0-only cache key or stale elements. Also exercise Unity's internal Mesh LOD ranges. |
| Quads/submeshes | Mixed quads + triangles, topology changes with equal index counts, baseVertex and indexStart changes. | Stamp/string hash invalidate consistently; quad triangulation remains correct. |
| Import | FBX reimport with Read/Write off/on, Keep Quads and compression on/off; in-process and parallel imports. | Project notification clears the active preview; replacement meshes require refreshed context; no destroyed-object exceptions or leaked readable copies. |
| Cancel | Cancel during read, build, repair cache hit and native CoACD; repeat with a case needing V-HACD fallback. | No old publication or new fallback after the native call returns; previous generated meshes remain intact. Native calls themselves are not interruptible. |
| Tab/lifecycle | Leave/return, Live Preview off/on without an intervening update, close while a worker runs, reload scripts. | No duplicate callbacks, retained source references or old wire meshes; detached worker completion cannot touch the closed tab. |
| Result/save | Generate, unmarked edit, refresh preview, Generate again, save in a disposable model. | New preview is not masked by old result; only the second Generate is trusted for saving. Same-stamp save freshness without Generate remains outside the cheap-stamp guarantee. |
| Cost | Dense model, unchanged sliders/one changed row, repeated Cancel; Profiler allocations and main-thread slices. | Record actual timings/GC/mesh counts; do not assume the 4 ms reading budget can interrupt a single Unity mesh read. No full-geometry polling was added. |

## Scene-save dialog investigation

The original failure is not established as a collision-cache regression. On the same SHA, run `52660453337`:

- Attempt 1, job `162967334383`, runner `SASHARXN-meshlab-5`, Unity **6000.2.6f2**: **861 passed, 1 failed,
  37 skipped, 1 inconclusive**. The failing case was
  `FoliageNormalsToolTests.FiltersExcludeCollisionDisabledAndNonTriangleSubmeshesButIncludeLodTargets`;
  the unexpected log was `Cancelling DisplayDialogComplex: Scene(s) Have Been Modified`, for `Untitled`.
- Attempt 2, job `162980555224`, runner `SASHARXN-meshlab-2`, same editor/SHA: **862 passed, 0 failed,
  37 skipped, 1 inconclusive**. Exit code 2 with result `Skipped:Ignored` was accepted by the existing runner policy.
- Different runners weaken the retry as evidence of reproducibility. The downloaded job log shows no originating
  dialog call stack. Do not label the root cause fixed. `LodSourceRename` has a direct scene-save prompt, but that does
  not prove it ran during the Foliage case. The patch guards this entry point in batch/unattended execution only.

Repeat the isolated Foliage case, its whole fixture, and the **exact original shard 1 filter** from attempt 1 on both
original runners with 6000.2.6f2 (at least five serial attempts each), preserving logs/XML per attempt. Repeat on
6000.7.1f1 with its isolated template. Keep a failed attempt even if a retry passes. First failure should capture the
full Assert stack, active/loaded scenes and dirty flags, open editor windows, pending jobs and test order. Repeat the
interactive dirty-untitled-scene case in a disposable project. Do not suppress Assert messages, add blanket
`LogAssert.ignoreFailingMessages`, auto-save/delete user scenes or blame `LodSourceRename` without a stack.

Sources: [PR discussion](https://github.com/SashaRX/UnityMeshLab/pull/1076#issuecomment-8207920579),
[failed job](https://github.com/SashaRX/UnityMeshLab/actions/runs/52660453337/job/162967334383),
[retry](https://github.com/SashaRX/UnityMeshLab/actions/runs/52660453337/job/162980555224).
