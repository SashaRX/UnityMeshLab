# EditMode CI: sharding, evidence and memory admission

The Unity Tests workflow keeps four shards by default. `UNITY_TESTS_SHARDS`
and the existing self-hosted runner label are unchanged. No runner installation
or configuration is performed by this workflow.

## Required checks

- `plan` tests the planner/verifier and saves the exact matrix as
  `unity-editmode-plan/matrix.json`.
- `selftest` runs the fake-Unity launcher and memory-hook tests on hosted
  Windows 2022, alongside the real Unity jobs. It needs no Unity licence and is
  required by the final check, even if every Unity shard is green.
- The existing licensed runners execute one Unity process per shard. The final
  shard excludes fixtures assigned to earlier shards, including new/unlisted
  fixtures automatically.
- `result` downloads separate `unity-editmode-results-N` directories and
  verifies their XML against the saved matrix. It requires every dependency
  and the verifier to succeed, and saves `unity-editmode-audit` on success or
  verification failure.

The verifier checks the expected artifact set, result/header consistency,
passing cases, failed suites, filter ownership, duplicate IDs within an XML,
and cross-shard duplicate identities. Aggregate case instances must equal
NUnit's **Assembly** `testcasecount`, not just each filtered root's count.
Identical parameterized display names with distinct IDs in one shard retain
their multiplicity. A same-commit/template unfiltered reference can additionally
check exact identity multiplicities.

## A crash, also one on exit

`Tools~/run-editmode-tests.ps1` fails a run whose Unity process ends with any
code other than 0, or 2 for cases not passed, even when `tests.xml` is complete
and every case passed (a crash while the Editor shuts down). For such a code it
prints the last 200 lines of `unity.log` into the job's output, each cut at 400
characters, so the crash's own account can be read from the job log without
the `unity-editmode-results-N` artifact. An ordinary failed run (code 2) prints
its failed cases as before and no log lines.

Every run also prints the log's lines from `Cleanup mono` on (at most 20): the
threads Mono could not stop at exit and the debugger agent's last word. A
shard that passes can be compared there with one that crashed on exit.

### The crash of shard 2 on exit (December 2026)

On the six native Windows runners (`<computer>-meshlab-<n>`, one machine) shard
2 often ended with code -1073741819 after all its tests passed. All six crash
dumps kept there have the same stack on the main thread:

```
D3D12Core.dll+0x1f0a5            access violation, reading
Unity!D3D12PipelineCacheLibrary::SaveCache
Unity!D3D12PipelineCache::~D3D12PipelineCache
Unity!GfxDeviceD3D12::~GfxDeviceD3D12
Unity!DestroyGfxDevice
Unity!Application::Exit
```

Unity 6000.2.6f2 saves its Direct3D 12 pipeline cache as it closes the graphics
device, and the crash is inside Direct3D there. None of the package's code is on
that stack, and every other thread was waiting. Why it happens on shard 2 and on
that machine only is not known. The script therefore starts Unity with
`-force-d3d11`, as the package's other test and benchmark scripts do: no
Direct3D 12 device, no such cache. The exit code is still judged as before. The
job log names the API the Editor ran on (`Graphics API:`).

What this costs: CI no longer runs the GPU tests on Direct3D 12. For a change to
a shader or a compute kernel run them there by hand, see
`GRAPHICS_API_VALIDATION.md`. Try CI without the argument again after a Unity
upgrade.

The two `abort_threads: Failed aborting id` lines every shard has on that machine
are not the crash: passing shards have them too. The script also passes
`-disableManagedDebugger`; it was tried first and did not stop the crash.

## Fixture weights

The checked-in weights were refreshed from all twelve shard XMLs of successful
main runs [50336734056](https://github.com/SashaRX/UnityMeshLab/actions/runs/50336734056),
[50418819690](https://github.com/SashaRX/UnityMeshLab/actions/runs/50418819690) and
[50495691488](https://github.com/SashaRX/UnityMeshLab/actions/runs/50495691488).
Use the maximum measured duration of each fixture across the supplied runs,
then sum the maxima of the unlisted fixtures. Taking the maximum of each
shard's total unlisted time loses the other shards' short fixtures.

Precise fixture `duration` values, including zero, have no artificial floor.
Only legacy timestamp-only zero durations with whole-second precision use a
0.5-second estimate. `test-run.duration` is unsuitable for balancing: the
observed shard-2 ancestor clock resets while earlier fixture records remain.

Refresh only from complete, verified successful results. In PowerShell 7:

```powershell
$xmls = @(Get-ChildItem 'C:\Temp\MeshLabResults' -Recurse -Filter tests.xml |
    Sort-Object FullName | ForEach-Object FullName)
if (!$xmls.Count) { throw 'No result XMLs found' }
$text = (& python .\Tools~\editmode_shards.py weights @xmls) -join "`n"
if ($LASTEXITCODE -ne 0) { throw 'Weight generation failed' }
[IO.File]::WriteAllText((Join-Path $PWD 'Tools~\editmode-shard-weights.txt'),
    $text + "`n", [Text.UTF8Encoding]::new($false))
python .\Tools~\editmode_shards.py plan --shards 4 --weights .\Tools~\editmode-shard-weights.txt --summary
```

Weights estimate test time only. Checkout, import, compilation, hook waits,
runner speed and competing workloads still affect wall time. Replaying old
fixture timings under a new assignment is not an actual CI benchmark.

## Windows validation, without installing a runner or hook

Run from this repository in **PowerShell 7**, with Python 3 on PATH:

```powershell
$ErrorActionPreference = 'Stop'
python -m unittest discover -s 'Tools~' -p 'test_editmode_shards.py' -v
if ($LASTEXITCODE -ne 0) { throw 'Shard self-tests failed' }
pwsh -NoProfile -File .\Tools~\run-editmode-tests.test.ps1
if ($LASTEXITCODE -ne 0) { throw 'EditMode runner self-tests failed' }
pwsh -NoProfile -File .\Tools~\wait-for-memory.test.ps1
if ($LASTEXITCODE -ne 0) { throw 'Memory-hook self-tests failed' }
```

The fake Unity on Windows is a small `.exe`, built with the installed .NET
Framework C# compiler. Its argv reaches PowerShell through an encoded
environment value. A `.cmd` would incorrectly interpret the production
filters' `^`, `|`, `!` and parentheses. These tests do not change the installed
hook, `.env`, tasks, Unity licence, source package or template.

### Unity 6000.2.6f2

The following runs the shards **sequentially** on an idle Windows machine,
using the existing consumer template. Do not run it concurrently with an active
runner pool. The source and template remain read-only; generated projects are
isolated and deleted by `run-editmode-tests.ps1`. Outputs use a new directory.
This checks correctness, not parallel CI performance.

```powershell
$ErrorActionPreference = 'Stop'
$repo = (Get-Location).Path
$unity = 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe'
$template = 'C:\meshlab-ci\template' # use the actual existing template
$workRoot = 'C:\meshlab-ci\w'       # short path for generated projects
$out = Join-Path $env:TEMP ('UnityMeshLab-CI-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$matrixPath = Join-Path $out 'matrix.json'
$matrixText = (& python .\Tools~\editmode_shards.py plan --shards 4 `
    --weights .\Tools~\editmode-shard-weights.txt) -join "`n"
if ($LASTEXITCODE -ne 0) { throw 'Planning failed' }
[IO.File]::WriteAllText($matrixPath, $matrixText, [Text.UTF8Encoding]::new($false))
$matrix = $matrixText | ConvertFrom-Json
$common = @{
    Root = $repo
    TemplateProject = $template
    UnityPath = $unity
    WorkRoot = $workRoot
}
foreach ($shard in $matrix) {
    $runArgs = $common.Clone()
    $runArgs.Output = Join-Path $out ('unity-editmode-results-' + $shard.index)
    if ($shard.filter) { $runArgs.TestFilter = $shard.filter }
    & .\Tools~\run-editmode-tests.ps1 @runArgs
}
python .\Tools~\editmode_shards.py verify --matrix $matrixPath `
    --results-root $out --json (Join-Path $out 'shard-audit.json')
if ($LASTEXITCODE -ne 0) { throw 'Shard coverage verification failed' }
Write-Output "Results: $out"
```

For an additional identity comparison, retain the same checkout/template and
variables from the previous block, and run one unfiltered reference:

```powershell
$reference = Join-Path $out 'reference'
& .\Tools~\run-editmode-tests.ps1 @common -Output $reference
python .\Tools~\editmode_shards.py verify --matrix $matrixPath `
    --results-root $out --reference (Join-Path $reference 'tests.xml') `
    --json (Join-Path $out 'shard-audit-with-reference.json')
if ($LASTEXITCODE -ne 0) { throw 'Reference identity comparison failed' }
```

## Memory-hook behavior

The default setup remains 6000 MB and 45 seconds. Higher configured memory
thresholds and longer intervals are retained; settings below 6000 MB or 45
seconds are rejected. An older runner without `MESHLAB_SETTLE_SECONDS` keeps
the conservative 120-second fallback.

Every runner under the same root uses the same exclusive file lock. It records
the last successful admission using the system monotonic clock. Admission
requires both sufficient free memory and the configured interval since the
previous admission. Waiting for memory counts towards the interval; another
unconditional sleep is unnecessary. Unknown or invalid state waits a full
interval. Memory is sampled again after waiting.

The 45-minute deadline includes lock contention, cooldown and memory waiting.
Timeouts, invalid counters and state-write failures fail the job. There is no
`starting anyway` branch. Logs report lock, memory and cooldown time separately.

GitHub runs this hook synchronously **before** the job's steps, by dot-sourcing
PowerShell. It cannot observe the subsequent Unity startup or reserve memory.
The implementation promises admission spacing and a fresh threshold check,
not guaranteed peak-RAM headroom. See
[GitHub's hook documentation](https://docs.github.com/en/actions/how-tos/manage-runners/self-hosted-runners/run-scripts).
The explicit `-DefineFunctionsOnly` parameter is for regression-test loading;
normal dot-sourced and `-File` entry points both enforce admission.

### Inspect installed settings without changing them

```powershell
$poolRoot = 'C:\meshlab-ci' # use the actual existing pool root
Get-ChildItem (Join-Path $poolRoot 'runners') -Directory | ForEach-Object {
    $envPath = Join-Path $_.FullName '.env'
    if (Test-Path -LiteralPath $envPath) {
        Write-Output $_.Name
        Select-String -LiteralPath $envPath -Pattern `
            '^(ACTIONS_RUNNER_HOOK_JOB_STARTED|MESHLAB_MIN_AVAILABLE_MB|MESHLAB_SETTLE_SECONDS)='
    }
}
```

The two subsequent observed main runs already use approximately 45 seconds.
A repository patch does not update installed copies. Installing the new hook
requires separate approval and an idle maintenance window with this pool's
listeners/workers stopped, so old and new hook processes cannot overlap.

For an approved hook-only update: preserve every existing `.env` value and the
registered instance count/labels; back up and atomically replace the single
shared hook at the verified installed path; truncate its lock state while the
pool is stopped so the first admission waits a full interval; then resume the
same instances and inspect the new phase logs. Do not rerun the setup script
with its default `Count=3` to make this small update: it also manages
registrations, template and tasks and removes instances above `Count`. The
observed later runs use instance names up to `meshlab-6`.

After an approved live CI run, compare the same duration boundaries, case
totals, memory thresholds, per-fixture times, Unity startup, hook phases and
final verdict. This patch does not require a shorter blind interval, a lower
memory floor, additional runners or a shared writable Unity Library.
