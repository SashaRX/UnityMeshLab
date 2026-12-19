# PR 974: physical stairs and Level_Plan A/B

## Revision and evidence boundary

The final PR head is `19fb890e7a7bd4bb2b3f081c29b01bbeef48108b`, not the earlier `92ee39ceb7`.
The before revision is the PR parent `4aea609bcfa6b31aa89c8fd25d6a695c534c3342`.
The A/B runner uses exact archived production sources from these revisions. It copies the same diagnostic test into both.
It reproduces the original PR A/B and does not include the local follow-up Destair source in its archived after side.
It does not replace before with `StructurePlacement=false`: both calculations enable structure placement.

The [PR description](https://github.com/SashaRX/UnityMeshLab/pull/974) quotes the Level_Plan report of 18 December,
13:45: `Area_0_01_Staircase`, 54 probes, including 21 structure probes and 16 isolation probes for leaks of 0.15–0.3.
The original report, its settings snapshot, game scene and Unity installation were unavailable in this workspace.
These historical numbers are not a new measurement. The result after PR 974 is unknown until the runner executes.
In particular, `54 - 16 = 38` is not a predicted probe count: corner placement, thinning and other passes can also change it.

## Synthetic physical EditMode tests

`ProbeDiagonalStairTests` creates temporary stair meshes, colliders and scene objects and uses the real production
placement path with `StructurePlacement=true` and Unity's `Lightmapping.Tetrahedralize`. Its 15 cases include 11 physical flights (yaw 30/45/60 degrees with 0.15/0.20/0.25 m rise over a 0.30 m tread,
plus 33.690/36.870 degrees), three measured threshold cases (0.20/0.49/0.60), and exception cleanup.
Each physical flight checks 99 held-out sample points; a closed inclined MeshCollider slab lies below the box treads. These tests must execute in Unity, not a Python mirror or a .NET shim.

Run the physical fixture in a generated project through the package's existing runner. `TemplateProject` is a small
Unity 6000.2.6f2 test project with package dependencies already configured:

```powershell
$env:MESHLAB_STAIR_METRICS_DIR = 'C:\Temp\PR974-PhysicalStairs\metrics'
pwsh -File .\Tools~\run-editmode-tests.ps1 `
  -Root . `
  -TemplateProject 'C:\Unity\MeshLabTemplate' `
  -UnityPath 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' `
  -Output 'C:\Temp\PR974-PhysicalStairs' `
  -TestFilter 'SashaRX.UnityMeshLab.Tests.ProbeDiagonalStairTests;SashaRX.UnityMeshLab.Tests.ProbeOutlineStairAcceptanceTests'
```

The filter selects 50 ordinary cases: 15 physical/lifecycle cases and 35 outline acceptance cases. The latter
include 12,688 straight raster strip configurations (four widths/axis choices, primitive slopes up to denominator
19, both signs and all raster phases), 33 strict rotated rectangles and a sweep of 267 phase/angle configurations, cyclic-start and winding invariance, and negative
controls for corners, diagonal notches, holes, a real monotonically turning flight, a free-standing wall and a narrow self-crossing regression.
The earlier PR head left 30 and 26 corners for 2:3 and 3:4 instead of four. The follow-up Destair fix recognises
digital straight lines by intersecting the inequalities from the cell centres on either side of boundary edges.
The room outline tolerance, minimum turn, minimum face and leak thresholds are unchanged. The exact production
C# and these NUnit methods passed under .NET with UnityEngine 2021.1 mathematical types; this is not a Unity Editor
run. The physical fixture and Level_Plan results must still be produced on Unity 6000.2.6f2.
A raster-equivalent subcell shape cannot be reliably distinguished from a real diagonal; short uncertain caps
and jogs are retained rather than globally smoothing the outline. A candidate whose nonadjacent sides touch or
cross falls back to the original turning points. The broader rotated rectangle sweep permits one additional turn
only close to a real end cap, never mid-flight or instead of a real end corner.

## Level_Plan before/after capture

Run PowerShell 7 from the patched UnityMeshLab checkout:

```powershell
pwsh -File .\Tools~\run-pr974-stair-ab.ps1 `
  -PackagePath . `
  -SourceProject 'C:\LostInExtraction\fps-project' `
  -UnityEditor 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' `
  -ArtifactsPath 'C:\Temp\PR974-LevelPlan'
```

If several scenes have the name Level_Plan, specify the exact `-ScenePath 'Assets/.../Level_Plan.unity'`.
If the short room name is duplicated, specify the exact qualified `-Zone` key printed by the diagnostic.
The script checks that both revision objects are available locally; fetch their Git history if needed.

The original project is copied once to an input snapshot. Unity opens generated copies only. The capture runs one
selected room with its neighbour context. It does not run the UI's subsequent whole-level/open-space pass, apply
probes, modify a LightProbeGroup, save a scene, or bake lighting. The generated projects are removed by the existing
runner; the input snapshot, package snapshots, logs and evidence remain in the new GUID-named output directory.
Allow disk space for the input snapshot, one generated game project and its imported Unity Library.

Project scene rules in `ProjectSettings` and saved area definitions in `Library/MeshLab/ProbeAreas` are copied and
recorded. The script also snapshots top-level local `file:` package dependencies. It stops on symlinks/reparse points,
local package archives and nested local dependencies, which need an explicit physical snapshot to keep all imports
away from the original working tree. Embedded UnityMeshLab is removed only from the generated snapshot so it cannot
shadow the A/B package.

### Settings

Without `-SettingsJson`, the script writes a complete fresh diagnostic configuration to `settings.json`: prone pose
0.2 m radius / 0.5 m height, 0.05 m cells, 0.3 m step height, 1.5 m margin, structure placement enabled, both Unity
and Bakery baked lamps enabled, default spacing and redundancy. The same file is used for both revisions.
These are not claimed to be the settings of the historical 54-probe report.

For matching the original report, supply its settings as `-SettingsJson 'C:\Temp\stair-settings.json'`.
Use the generated JSON as the schema. Unspecified fields keep the documented diagnostic defaults.
The output stores effective settings, scene rules, area definitions, exact package SHA, Unity version, scene SHA256,
and a SHA256 inventory of scene dependencies under Assets and other packages (including their `.meta`) and ProjectSettings.
UnityMeshLab package source is excluded from that input fingerprint because it is the deliberate A/B change. The
resolved dependency graph is also compared with only the UnityMeshLab entry removed. Shared local package copies
are fingerprinted before and after each run; mutation fails the comparison.

### Output and acceptance

Each side exports:

- `metrics.json`: final accepted probes and purposes, isolation and room-structure counts, added coverage/isolation counts, rejected
  probes, every player sample's coordinate/zone/hull coverage/leak, maximum/mean/p95 leak among covered samples,
  counts above 0.1 and 0.5, probes inside geometry (except intentional MovingCentre probes), cell size and grid rotation.
- `probe-report.txt`: the actual production report for that calculation.
- `tests.xml` and `unity.log`: actual NUnit outcome and Unity diagnostics.
- `resolved-packages-lock.json`: actual resolved packages for verifying that transitive dependencies stayed the same.

`comparison.json` contains before/after/delta values and acceptance reasons. The script rejects empty, failed,
skipped or inconclusive capture runs. For direct A/B it requires identical input fingerprints, effective settings,
rules/areas and player sample coordinates. Missing samples are not allowed to make coverage or leak averages look better.
The after result must have no player samples outside the hull, no measured leak above the production heavy-leak
threshold 0.5, no accepted probe inside geometry, and no increase in accepted isolation probes. A failure preserves
the metrics for investigation; it does not change a threshold or alter the scene to force a pass.

The comparison states `geometricCriteriaPassed` and `lightingQualityValidated=false` separately, counts newly
leaking points above 0.1, and lists every covered sample whose leak worsened (numerical noise tolerance 0.00001).
The 0.1 threshold is still reported. PR 974 deliberately allows measured leakage between 0.1 and 0.5 to remain for
blending, so fewer isolation probes alone do not demonstrate equivalent lighting. The layout's cumulative note about
points left to blending is retained for reference; comparison uses final point measurements and accepted probes.

## Visual lighting comparison still required

Geometric blocked-probe weight is a risk proxy, not a measurement of baked radiance. After the geometric checks,
use two disposable project copies with the same bake settings, lighting, camera exposure and stair route. Apply the
respective generated result and bake only in those disposable copies. Compare the bottom and top landings, both
inner/outer flight ends, the wall-side tread corners and the region under the upper flight. Use the same camera and
a moving probe-lit sphere/character at low, middle and head height. Record screenshots and luminance/colour deltas
at fixed route coordinates; investigate bright bands or dark transitions even if geometric acceptance passes.

The supplied capture deliberately performs no bake or scene edits, in accordance with the task restriction. No
Level_Plan lighting quality pass should be claimed until this visual comparison is actually performed.
