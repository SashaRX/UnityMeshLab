# EditMode tests in CI

How `.github/workflows/test.yml` runs every EditMode test, what it checks beside the tests, how to run the same thing
by hand, and how the Windows runners keep their memory.

| File | What it is |
|---|---|
| `.github/workflows/test.yml` | The workflow *Unity Tests*; the required check is *EditMode tests* |
| `Tools~/editmode_shards.py` | `plan`, `weights` and `verify` of the shards |
| `Tools~/editmode-shard-weights.txt` | Seconds per fixture, from real runs |
| `Tools~/run-editmode-tests.ps1` | One run of Unity in a new, isolated project |
| `Tools~/setup-windows-runners.ps1` | Makes, repairs and removes the runners of one Windows machine |
| `Tools~/wait-for-memory.ps1` | The hook a runner calls before a job |

## The jobs

| Job | Where | What it does |
|---|---|---|
| `plan` | GitHub | Tests `editmode_shards.py`, splits the fixtures and saves the plan as `unity-editmode-plan` |
| `selftest` | GitHub, Windows 2022 | Tests the runner script and the memory hook against a fake Unity. No licence needed |
| `editmode` | Self-hosted, label `vars.UNITY_TESTS_RUNNER` (`meshlab-unity`) | One Unity per shard; `vars.UNITY_TESTS_SHARDS` shards, 4 when not set |
| `result` | GitHub | Checks the results against the plan; red when any job before it is not green |

A pull request from a fork runs none of them: its code never reaches the licensed machine.

**Every test runs exactly once, whatever the weights say.** The first shards each have a list of fixtures, balanced by
seconds. The last shard excludes those lists and takes everything else, so a new fixture falls to it by itself.

**`verify` does not trust the plan.** It wants one result per shard, no failed case or suite, no case in two shards,
each case in the shard whose filter names it, and as many cases in all as the test assembly has. A shard whose filter
matched nothing cannot pass unseen. The audit is uploaded as `unity-editmode-audit`.

## What fails a run

`run-editmode-tests.ps1` passes a run only when `tests.xml` is complete, no case or suite failed, at least one case
passed, and Unity ended with code 0. Code 2 passes only when every case that did not pass was ignored.

- For any other code the last 200 lines of `unity.log` are printed. A crash on exit leaves a complete, green
  `tests.xml`, so the log's end is the only account of it.
- Every run prints what the log says from `Cleanup mono` on, and the graphics API the editor ran on
  (`Graphics API:`).
- The generated project is deleted at the end. A run that was cancelled cannot do that, so the next run removes what
  earlier ones left. A project whose `run.lock` is still held is never touched.

### Why CI runs on Direct3D 11

In December 2026 one shard often ended with code -1073741819 after all its tests had passed, on one Windows machine.
Six crash dumps have the same stack on the main thread:

```
D3D12Core.dll+0x1f0a5            access violation, reading
Unity!D3D12PipelineCacheLibrary::SaveCache
Unity!D3D12PipelineCache::~D3D12PipelineCache
Unity!GfxDeviceD3D12::~GfxDeviceD3D12
Unity!DestroyGfxDevice
Unity!Application::Exit
```

Unity 6000.2.6f2 saves its Direct3D 12 pipeline cache as it closes the device and crashes inside Direct3D. Nothing of
the package is on the stack. Why that shard and that machine only is not known. The script starts Unity with
`-force-d3d11`, so there is no such device and no such cache.

- CI therefore does not run the GPU tests on Direct3D 12. For a change to a shader or a compute kernel run them by
  hand, see [GRAPHICS_API.md](GRAPHICS_API.md). Try without the argument again after a Unity upgrade.
- `-disableManagedDebugger` was tried first and did not stop the crash. It stays because the debugger's socket fails
  on those runners.
- The two `abort_threads: Failed aborting id` lines are not the crash. Green shards have them too.

## Weights

A weight is the longest time a fixture took in the runs given. Fixtures under one second are not listed; their times
are summed into the `*` line, which the last shard starts with. The runs the present file came from are named in its
first lines. Take fixture times only: `test-run.duration` is reset by a domain reload.

Refresh from complete green runs, in PowerShell 7:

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

Weights estimate test time only. Checkout, import, compilation and the wait for memory come on top.

## By hand on Windows

The scripts' own tests need PowerShell 7 and Python 3, no Unity:

```powershell
python -m unittest discover -s 'Tools~' -p 'test_editmode_shards.py' -v
pwsh -NoProfile -File .\Tools~\run-editmode-tests.test.ps1
pwsh -NoProfile -File .\Tools~\wait-for-memory.test.ps1
```

One run of all tests, or of some with `-TestFilter`:

```powershell
pwsh -File .\Tools~\run-editmode-tests.ps1 -Root . `
  -TemplateProject 'C:\meshlab-ci\template' `
  -UnityPath 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' `
  -WorkRoot 'C:\meshlab-ci\w' -Output 'C:\Temp\EditMode'
```

The template is any project with `Assets`, `Packages` and `ProjectSettings`; it and the checkout are only read. Keep
`-WorkRoot` short: some transfer captures pass 260 characters under `%TEMP%`.

All shards one after another, with the check at the end. Do this on an idle machine, not beside a busy runner:

```powershell
$ErrorActionPreference = 'Stop'
$out = Join-Path $env:TEMP ('UnityMeshLab-CI-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$matrixPath = Join-Path $out 'matrix.json'
$matrixText = (& python .\Tools~\editmode_shards.py plan --shards 4 `
    --weights .\Tools~\editmode-shard-weights.txt) -join "`n"
if ($LASTEXITCODE -ne 0) { throw 'Planning failed' }
[IO.File]::WriteAllText($matrixPath, $matrixText, [Text.UTF8Encoding]::new($false))
$common = @{
    Root = (Get-Location).Path
    TemplateProject = 'C:\meshlab-ci\template'
    UnityPath = 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe'
    WorkRoot = 'C:\meshlab-ci\w'
}
foreach ($shard in ($matrixText | ConvertFrom-Json)) {
    $runArgs = $common.Clone()
    $runArgs.Output = Join-Path $out ('unity-editmode-results-' + $shard.index)
    if ($shard.filter) { $runArgs.TestFilter = $shard.filter }
    & .\Tools~\run-editmode-tests.ps1 @runArgs
}
python .\Tools~\editmode_shards.py verify --matrix $matrixPath `
    --results-root $out --json (Join-Path $out 'shard-audit.json')
```

To compare the names of the cases too, run once without a filter on the same checkout and template and add
`--reference <that run>\tests.xml` to `verify`.

## Memory on the runners

Several runners share one machine and one Unity peaks near 3 GB. A runner calls `wait-for-memory.ps1` before a job
starts. It lets the job in when both are true:

- free memory is at least `MESHLAB_MIN_AVAILABLE_MB` (6000, not less);
- the previous job was let in at least `MESHLAB_SETTLE_SECONDS` ago. The setup script writes 45; without the setting it
  is 120; the range is 45 to 600.

The runners of one folder share a lock file, which holds the time of the last admission by the system's monotonic
clock. A damaged or missing time counts as "just now". Memory is read again after every wait. After 45 minutes, or when
the counter cannot be read, the job fails; it never starts anyway.

**The hook returns before the checkout and before Unity starts.** It spaces the starts and checks memory at that
moment. It does not reserve memory.

A change of the script in the repository does not reach an installed runner. `setup-windows-runners.ps1` installs it.
That script also removes every instance above `-Count`, and `-Count` is 3 when not given: pass the number the machine
has. Run it while no job is running, so that an old and a new hook never run side by side.

To see what is installed, without changing it:

```powershell
$poolRoot = 'C:\meshlab-ci'
Get-ChildItem (Join-Path $poolRoot 'runners') -Directory | ForEach-Object {
    $envPath = Join-Path $_.FullName '.env'
    if (Test-Path -LiteralPath $envPath) {
        Write-Output $_.Name
        Select-String -LiteralPath $envPath -Pattern `
            '^(ACTIONS_RUNNER_HOOK_JOB_STARTED|MESHLAB_MIN_AVAILABLE_MB|MESHLAB_SETTLE_SECONDS)='
    }
}
```
