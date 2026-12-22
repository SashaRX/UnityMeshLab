# PR976 — Rooms by structure integration validation

Checked upstream head: `327574a722f2cac5521b4a6dfa8f9e65f8199309`.

## Scope

These tests exercise the real Light Probes tab's calculation entry point, its incremental area/room read (`UiJob`), and its
calculation (`ProbeRun`) on scene objects. They do not substitute a fabricated area scope or `ProbeRunResult`.

`ProbeStructureLifecycleTests` covers cancellation, scene transitions, retries, saved user selections and exclusions.
It contains 15 cases, including a coroutine test of the shipped `roomsFromGeometry=true` route. That test lets actual
editor updates pass through PlayerSpace, delayed room discovery, the finder job, the delayed calculation start and both
calculation phases. It waits for the final published result rather than treating a temporary `run == null` gap as completion.
The remaining cases turn independent geometry discovery off so it cannot mask a broken structure default.
`ProbeStructureShellTests` checks the complete calculation with actual meshes and colliders. Its rules deliberately do not
name `StaticModules`: before the area is read, the six wall/floor/roof meshes are furniture; after Calculate, capture must
classify those exact renderers as the room's architecture. A crate in `StaticProps` and a crate under a different
`StaticModules` object must remain furniture. The completed room result must contain accepted probes and player use points.

The test fixtures create disposable scenes under a unique temporary `Assets/MeshLabStructureIntegration_*` directory.
Only these new empty test scenes are saved to give the per-scene state real identities. Their geometry, temporary assets,
cached areas/drafts, preferences, editor callbacks and project-rule overrides are cleaned up after each case.

This work does not repeat PR974's diagonal stair geometry, outline simplification, FixLeak threshold, stair angles or
inter-floor leakage tests. No placement threshold is changed by this validation suite.

## Run the integration suite in Unity 6000.2.6f2

Use an activated local Unity 6000.2.6f2 and a matching template project. The existing package runner copies the package and
template into a generated project and executes the tests there; it does not open or edit the template project.

```powershell
pwsh -NoProfile -File .\Tools~\run-editmode-tests.ps1 `
  -Root (Get-Location).Path `
  -TemplateProject 'D:\Unity\MeshLabTemplate' `
  -UnityPath 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' `
  -Output 'D:\Temp\MeshLab-PR976-Integration' `
  -TestFilter 'SashaRX.UnityMeshLab.Tests.ProbeStructureLifecycleTests;SashaRX.UnityMeshLab.Tests.ProbeStructureShellTests' `
  -TimeoutSeconds 1800
```

The runner retains `tests.xml` and `unity.log`. It fails on a nonzero Unity exit, an incomplete/missing XML result, failed
tests or suites, or a filter that passes no test. Test Runner exits itself; do not add `-quit` to this command.

## Real Level_Plan capture

The opt-in test is `ProbeStructureLevelPlanTests.NineDetectedRoomsCompleteTheCalculationWithoutChangingTheScene`.
It is ignored during an ordinary package test run. Once requested through the dedicated runner, missing inputs, a wrong
Unity version, an absent isolation token, a missing scene or a wrong room inventory fail the capture instead of skipping it.

```powershell
pwsh -NoProfile -File .\Tools~\run-pr976-structure-ab.ps1 `
  -PackagePath (Get-Location).Path `
  -SourceProject 'C:\LostInExtraction\fps-project' `
  -UnityEditor 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' `
  -ArtifactsPath 'D:\Temp\MeshLab-PR976-LevelPlan' `
  -TimeoutSeconds 7200
```

The runner finds `Level_Plan.unity` only if exactly one file has that name. Otherwise supply its exact project-relative
path with `-ScenePath 'Assets/.../Level_Plan.unity'`. It verifies `ProjectSettings/ProjectVersion.txt` and the test also
checks `Application.unityVersion == "6000.2.6f2"` in the running editor.

The first phase creates one physical snapshot of `Assets`, `ProjectSettings` and `Packages`. It hashes every file,
including `.meta`, and verifies the copy. Direct local package dependencies are copied into the owned working directory;
links/reparse points and unresolved nested local dependencies are rejected so Unity cannot follow them back to the source.
The original project is never opened in Unity. Each feature mode then runs through the existing isolated-project runner.
All source trees and the package source trees are checked again on exit. The operation is disk intensive because the full
game inputs are copied and hashed.

### What “before” and “after” mean

This is an explicitly controlled **feature OFF/ON comparison at the same package code**, not a claim that two historical
revisions were executed:

| Input | Before | After |
| --- | --- | --- |
| `structureByDefault` initially | `true`, with no structure area | `false`, fresh area set |
| Structure area | Absent; default is already consumed | Added by the real Calculate action |
| Independent geometry room discovery | Off | Off |
| Already named rooms | Seen but unticked | Seen but unticked |
| Discovered structure rooms | Not in the room phase | In the first room phase; ticked at its end where the player stands in them |
| Open-space phase | Runs through `ProbeRun.Calculation` | Runs after the rooms through `ProbeRun.Calculation` |
| Rules, source scene and tab settings | Same snapshot/fresh diagnostic defaults | Same snapshot/fresh diagnostic defaults |

Turning off independent geometry room discovery prevents that separate feature from masking a broken structure default.
Leaving already named rooms unticked concentrates the room phase on the newly discovered nine. These diagnostic settings
are recorded and are not claimed to reproduce the settings of the unavailable historical screenshot.

The expected feature comparison is **0/9 versus 9/9 room-phase participation**. It does not assume there were no probes
physically inside the room bounds before: the open-space phase may already put some there. The capture records both
`acceptedOwn` (probes assigned to this room by its room phase) and `allAcceptedInsideBounds` (all accepted probes, including
open space, whose coordinates lie within this room's bounds).

### Identity and acceptance

The report in PR976 documents nine discovered rooms but names only six: `Garage_A1_1`, `GarageBlock_C`, `FairStall`, `Cafe`,
`Entrance`, `Univer_Facade_BC`. This test does not invent the remaining names. It discovers all nine from the real scene,
checks those six anchors, and exports each object's full hierarchy path, unique zone key and Unity `GlobalObjectId`.
Both feature modes must contain exactly the same nine identities. Duplicate short names or duplicate hierarchy paths
are not treated as the same object.

If an authoritative nine-object inventory exists, pass it with `-ExpectedInventory <path-to-discovered-rooms.json>`.
The comparison then also requires exact identity equality with that supplied inventory. Without it, the test establishes
the newly measured nine-object inventory, its six documented anchors and stable OFF/ON identity; it cannot establish the
identity of the three unnamed objects in the original screenshot.

The ON capture requires every discovered room to take part in the first room phase and to be decided by it
(`Standing`, from the room's own space analysis): the ticked rooms are exactly those the player stands in, each with own
accepted probes or a note naming it; a room the player stands nowhere in keeps no own probe and is named in the notes as
left to the open space. Every room needs opaque shell geometry in the actual mesh capture. Probes inside the bounds,
player use points and points outside the hull of the ticked rooms are recorded per room and written to the test output,
not asserted. It also
records all inferred `StaticModules` shell paths/IDs, exact shell paths per room, furniture source counts and room probe
coordinates. Every `StaticModules` shell from the initial structure report must reach the live calculation scope, and all
of its captured opaque sources must become architecture. This check includes shells under already named rooms; it does
not assume that the four historically mentioned containers all belong to the nine newly discovered rooms or invent their
identities. The separate disposable-scene test supplies the negative control for similarly named prop containers.

Room-phase coverage uses a different sample population when the feature is off: no room phase means no room player
samples. Such coverage is recorded as `coverageMeasured=false`, `outside=-1`, `coveredShare=-1`, rather than a misleading
zero uncovered count. The two sample sets must not be compared as an improvement percentage. The ON result's own
coverage is checked in its own denominator. Baked lighting appearance remains a separate visual check; this suite does
not change or bake lighting.

### Evidence retained

Each execution creates a new GUID-named directory and leaves:

- `run-info.json`: source/package fingerprints, checked Git head, settings and comparison definition.
- `before/` and `after/`: `tests.xml`, `unity.log`, `discovered-rooms.json`, `metrics.json`, `probe-report.txt`,
  `resolved-packages-lock.json`.
- `comparison.json`: input-identity checks and per-room OFF/ON participation, physical probe counts and shell classification.
- The physical input snapshot and copied local dependencies only when `-KeepInputSnapshot` was requested; by default the
  runner removes these large owned copies on exit and retains the evidence.

The requested capture must run exactly one passing test in each mode. No ignored capture, empty metrics file, incomplete
run or dependency mismatch counts as success. Environment variables are scoped to the runner process and restored on exit.

## Status of this deliverable

The C# tests and runner are executable validation code. An actual Unity 6000.2.6f2 installation and the game project's
Level_Plan assets are required to obtain physical results. Compile-check results are reported separately by the review;
a reference-assembly compile is not an EditMode run. No Level_Plan room counts, probe counts or coverage measurements are
claimed merely because this capture code was written.
