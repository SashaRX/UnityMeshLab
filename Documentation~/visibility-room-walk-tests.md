# Visibility: Walk into rooms regression tests

The physical regression fixture complements the eight data-only cases in
`Tests/Editor/VisibilityRoomWalkTests.cs`. Its purpose is to exercise the actual
Unity collider, NavMesh and visibility paths introduced by
[PR #530](https://github.com/SashaRX/UnityMeshLab/pull/530), including
the fixes merged at `700159f742e128c06666224de56b2cadf91fbe83`.
The patch was prepared against main
[`9a52e81ed4379c4ba0988e8517bb3bbdf766f3d0`](https://github.com/SashaRX/UnityMeshLab/commit/9a52e81ed4379c4ba0988e8517bb3bbdf766f3d0)
(package version 1.2.233).

## Coverage

`VisibilityRoomWalkPhysicsTests` adds 12 cases built around temporary scene
objects, native NavMesh building and actual visibility capture. Connection
tests reach the production `Physics.RaycastAll` path through ordinary
`VisibilityScene.Capture`. Distance-only and always-blocked predicates appear
only in negative controls, never as the obstruction callback of the capture
being tested. Geometry cases combine native builds with the existing A*
reflection fixture. Final classification runs `VisibilityAnalysis.Run` against
the captured renderer geometry, with GPU rendering disabled for the headless run.

| Scenario | Required result / negative control |
|---|---|
| Global Unity bake with additive scenes and an open door | Interior viewpoints and `Visible`; disabling Walk into rooms removes the extension and produces `Hidden` for the interior target. |
| Sealed room behind a thin wall, on an ordinary player-blocking layer and Ignore Raycast | The nearby interior stays unreachable and `Hidden`; proximity alone must not reconnect it. |
| Ground and building walls in separate additive scenes | The extension build respects the other scene's blocking geometry. |
| Passage that only fits the crouching body | Crouch enabled reaches the interior; standing-only navigation does not. |
| Roof and disconnected platform | Neither surface acquires viewpoints from the street. |
| Trigger, player-ignored collision layer and reference root | Each eligibility control prevents a nonblocking collider from falsely sealing a connection. |
| Geometry fixed during review | Oversized authored triangles, interior overlap and partial coverage retain reachable new walking. |

The capture helper compares the registered NavMesh triangles and live
`NavMeshData` objects before and after capture. This also applies to repeated
Walk into rooms toggles and door closure. The runner retains the two existing
fault-injection cases in `VisibilityNavMeshTests`, which check destruction when
triangulation fails before and after temporary data registration.

The thin-wall checks first require that the native builder produced the interior
and that distance-only joining incorrectly adds it. The roof and platform checks
likewise require their native surfaces to exist. For the split-floor eligibility
controls, an always-blocked join must reject the room. If voxelisation merges
the test gap, or no suitable native face exists for a geometry precondition, the
test fails explicitly; it never skips or accepts an unexercised scenario.

## Run on Windows

Use a checkout containing the test patch and an activated **Unity 6000.2.6f2**:

```powershell
& '.\Tools~\run-visibility-navmesh-tests.ps1' `
  -UnityEditor 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' `
  -ArtifactsPath 'C:\Temp\MeshLab-WalkIntoRooms'
```

The script defaults `PackagePath` to its own checkout. To use another checkout,
pass `-PackagePath 'C:\path\to\UnityMeshLab'` explicitly. The selected checkout
must contain the complete patch, including the physical test fixture and its
`.meta` file.

The launcher creates a fresh temporary project and copies the package into it.
It does not open the game project. It installs the AI and physics modules,
enables the package's tests, and pins the existing dependencies to Test Framework
1.6.0 and FBX Exporter 5.1.5. Registry access or cached packages are required.
Tests create their own temporary additive scenes and remove those scenes after
each case. The temporary project and the package snapshot remain available for
investigating failures.

## Acceptance and retained evidence

The runner requires at least the listed number of cases in each selected fixture
and every case to be `Passed`. A skipped or inconclusive case, missing AI fixture,
missing XML, nonzero Unity exit code, or a log from a different Unity version
fails the run. `-quit` is deliberately omitted so Test Runner can finish writing
its results before the editor exits.

| Fixture | Cases, at least |
|---|---:|
| `VisibilityNavMeshTests` | 11 |
| `ProbeNavMeshCaptureTests` | 13 |
| `VisibilityAnalysisTests` | 28 |
| `VisibilityRoomWalkTests` | 10 |
| `VisibilityRoomWalkPhysicsTests` | 12 |
| `VisibilityParkourTests` | 15 |
| `VisibilityWalkingReadTests` | 10 |
| `VisibilityWallsTests` | 4 |
| `VisibilityIncrementalTests` | 8 |
| `VisibilityCacheIntegrationTests` | 6 |
| **Total** | **117** |

The GUID-named result directory contains:

- `tests.xml`: individual NUnit test results and assertion failures.
- `unity.log`: import, compilation, physics/NavMesh and test diagnostics.
- `run-info.json`: Unity executable, required version, package snapshot,
  selected fixtures and expected case counts.
- `source-sha256.json`: source hashes of the tested package snapshot.

Test output also records viewpoint counts, visible sample counts, nearest sight
distance and the unchanged counts of registered triangles and live NavMeshData.

The run also retains `VisibilityNavMeshTests`, `ProbeNavMeshCaptureTests` and
`VisibilityAnalysisTests`, including the existing failure-path checks for
temporary `NavMeshData`. An empty test selection cannot produce a successful
result.

## Execution status

The authoring environment has no Unity executable. No Unity pass count is
claimed for this patch; the command above is the required physical validation.
Source or compile-only checks cannot validate `Physics.RaycastAll`, native
NavMesh building, or the resulting visibility classifications.

The environment also lacks .NET and PowerShell, so the launcher was reviewed
statically rather than executed here. The repository's ordinary
`Tools~/compile_check.py` run does not define `MESHLAB_AI_MODULE`; on its own it
does not compile the gated physical fixture. The isolated Unity launcher
enables the AI module in both Editor and test assemblies and rejects the run if
the expected physical cases are absent.

Available local checks passed: `git diff --check`, source/launcher case-count
consistency (12 new, 50 selected), AI version defines in both assemblies, unique
GUIDs for the new `.meta` files, and `compile_check.py --prepare-only`. The last
command only prepares copied sources and build projects; it is not a C# build
or an EditMode test result.
