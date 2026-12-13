# Bakery Light Probes regression validation

The optional Bakery adapter shares `ProbeSceneCapture.FixtureRenderers` with Unity lamps.
The integration must keep the object boundaries and nested traversal introduced in #869:
a rendered bulb can belong to a model or filed fixture above intermediate socket/helper nodes,
and its sibling shade belongs to that fixture. A room, open-ground root or shared props folder
does not become one fixture. Neighbouring objects and architecture still block the candidate ray.

## Fixed integration baseline

On 12 December 2026, PR #870 advanced from `940898cbd688b2145e5231997f62b6e5961104b4`
to `c17ff39bf008f7bc3763c9fa77c7aef6b5b1b908`. Commit
`316222404c03726c4a5949890edb60fc0bceb4a2` already integrated main
`5e4a0a55ccd44d92bab7ad3bb313963068c1fedb`, which contains #869.
The current adapter uses the corrected `FixtureRenderers`; it does not need another merge
to acquire that implementation. `ProbeSceneRules`, `ProbeSceneStructureReader` and
the existing structure/fill/lamp regression tests retain the main implementation.

## Coverage

| Fixture | Cases | Checks |
| --- | ---: | --- |
| `ProbeBakeryLightsTests` | 13 | Serialized contract, mesh normal including mirrored scale, sun selection, resets, all four settings combinations through JSON and copied solver settings, old settings with Bakery off |
| `ProbeBakeryHierarchyTests` | 31 | Nested fixture ownership, shared-folder boundaries, excluded descendants and ancestors, reference/volume/box filters, same-owner deduplication, separate nested/coincident owners, invalid Bakery fallback, captured lamp through candidate generation |
| `ProbeBakeryIntegrationTests` | 19 | Actual installed Point/LightMesh/Direct/Sky components, field and enum contracts, nested fixtures, exclusions, independent switches, deduplication, fallback, sun |
| **Strict Bakery run** | **63** | Every case must pass on Unity **6000.2.6f2** |

The contract doubles live in the existing `Tests/Fixtures` assembly, outside `Editor`,
one component per matching script file. They have the `SashaRX.UnityMeshLab.Tests` namespace
and are enabled only with `UNITY_INCLUDE_TESTS`. They are not substitutes for the actual
component fixture, which resolves the global vendor types and excludes both test assemblies.
Unity documents that MonoBehaviours in an `Editor` folder cannot be attached to GameObjects:
[reserved folder names](https://docs.unity3d.com/6000.2/Documentation/Manual/SpecialFolders.html).

Every Bakery fixture creates a separate unsaved additive scene, restores the former active
scene and closes only its own scene. No test saves a scene or creates a game asset.

## Run with installed Bakery

Prerequisites: an activated Unity **6000.2.6f2** editor, a complete local MeshLab checkout
containing these tests, an installed copy of Bakery and its dependencies, and access to the
Unity package registry or a populated package cache. The runner never downloads Bakery.

From the patched checkout on Windows PowerShell 5.1 or PowerShell 7:

```powershell
& .\Tools~\run-probe-bakery-tests.ps1 `
  -PackagePath 'C:\Work\UnityMeshLab' `
  -BakeryAssetsPath 'D:\BakeryTest\Assets\Plugins\ftLightmaps' `
  -UnityEditor 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' `
  -ArtifactsPath 'C:\Temp\MeshLab-Bakery'
```

The Bakery path above is an example, not an assumed installation location. Pass the actual
vendor directory below `Assets`. If the installation requires several asset directories, use
`-BakeryAssetsPath @('D:\BakeryTest\Assets\Plugins\ftLightmaps', 'D:\BakeryTest\Assets\VendorDependency')`.
Do not select the whole `Assets` tree. All required vendor directories must be supplied;
Bakery stored as an external UPM package is not supported by this Assets-copy runner.

The runner creates a fresh GUID-named project below the system temporary directory. It copies
MeshLab and the specified vendor assets, preserving their paths relative to `Assets`, and opens
only that temporary project. The source project and checkout are read as inputs. The temporary
project and results remain available after success or failure.

The following evidence is written under the printed results directory:

| File | Purpose |
| --- | --- |
| `tests.xml` | Actual NUnit outcomes and per-test output |
| `unity.log` | Unity version, import/compile diagnostics and test execution |
| `run-info.json` | Input paths, snapshot, filter and expected case counts |
| `source-sha256.json` | SHA-256 hashes of copied source, assembly, metadata and package inputs |
| `component-provenance.txt` | Actual component assembly identity, MonoScript path and SHA-256, written after the strict gate passes |

Success requires all **63** expected cases, every case `Passed`, the whole test run `Passed`,
Unity exit code zero, version **6000.2.6f2** in both log and fixture output, and provenance for
all four vendor component types. Missing XML, absent suites, partial discovery, skipped,
inconclusive or failed cases cannot produce success. Keep the case-count table in the runner
in sync when adding or removing cases.

Without installed Bakery, normal package test runs may ignore the optional actual-component
tests. Such a run is not an actual Bakery validation; this strict runner rejects those skips.

## Existing #869 guard tests

After the strict run creates its disposable project, run the preserved structure/area/lamp
fixtures there as a separate regression pass. Substitute the printed paths:

```powershell
$probeProject = 'C:\Users\USER\AppData\Local\Temp\UnityMeshLab-Bakery-RUN_ID'
$probeResults = 'C:\Temp\MeshLab-Bakery\UnityMeshLab-Bakery-RUN_ID'
$probeArgs = @(
  '-batchmode', '-nographics', '-projectPath', $probeProject,
  '-runTests', '-testPlatform', 'EditMode',
  '-testFilter', 'SashaRX.UnityMeshLab.Tests.ProbeFillAndLampTests;SashaRX.UnityMeshLab.Tests.ProbeSceneStructureTests;SashaRX.UnityMeshLab.Tests.ProbeAreasTests;SashaRX.UnityMeshLab.Tests.ProbeSceneCaptureTests',
  '-testResults', "$probeResults\main-guards.xml",
  '-logFile', "$probeResults\main-guards.log"
)
$probeCommandLine = ($probeArgs | ForEach-Object { '"' + $_ + '"' }) -join ' '
$probeRun = Start-Process -FilePath 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' `
  -ArgumentList $probeCommandLine -Wait -PassThru
if ($probeRun.ExitCode -ne 0) { throw "Unity guard tests exited $($probeRun.ExitCode). Inspect the XML and log." }
[xml]$probeXml = Get-Content "$probeResults\main-guards.xml" -Raw
$probeCases = @($probeXml.SelectNodes('//test-case'))
if ($probeXml.'test-run'.result -ne 'Passed' -or $probeCases.Count -eq 0 -or @($probeCases | Where-Object { $_.result -ne 'Passed' }).Count) {
  throw 'The #869 regression run was incomplete or did not pass. Inspect main-guards.xml.'
}
```

These commands intentionally let the Unity Test Runner terminate the test process. Do not
add `-quit` to `-runTests` or use `-runSynchronously` for a general regression pass.

## What these checks establish

The tests verify source capture, boundaries, filtering, settings and probe-candidate integration.
The actual-component suite validates the installed vendor's serialized surface; it records which
scripts were tested. It does not invoke a Bakery light bake, measure a baked level's visual quality,
or benchmark GPU performance. A .NET `compile_check.py` pass is separate compilation evidence
against reference assemblies and repository shims, not a Unity test execution result.
