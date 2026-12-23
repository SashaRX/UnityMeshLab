# Light probes: how to test a change of the placement

Four ways, from the cheapest to the one that needs a real level. Each says what it proves and what it does not.

| What you want to know | Run | Needs |
|---|---|---|
| Is the logic still right | The ordinary EditMode suite (`Probe*Tests`) | Unity |
| Does Calculate, from the tab's button, still take the rooms of the structure | [The structure tests](#the-structure-tests) | Unity, any small project as a template |
| Do stairs still get probes that do not leak through their slab | [The stair matrix](#the-stair-matrix) | Unity, the repository with the revision to compare with |
| What does a change do to a real level | [A/B on Level_Plan](#ab-on-a-real-level) | Unity, the game project that holds the level |

None of them bakes light. A calculation is judged by geometry (places outside the probes, light from behind a wall),
and how a baked level looks has to be checked by eye.

## What the three scripts share

`Tools~/run-pr976-structure-ab.ps1`, `Tools~/run-probe-stair-ab.ps1` and `Tools~/run-probe-stair-tests.ps1` need
PowerShell 7 and Unity **6000.2.6f2** (`-UnityEditor`; the scripts and the capture test check the version). Under
them runs `Tools~/run-editmode-tests.ps1`, which copies the package and a template project into a generated project
and runs the tests there. Do not add `-quit` to its command: the Test Runner ends Unity itself.

- The package is copied and hashed, and hashed again at the end. A change of it while the script runs fails the run.
- Links in the copied folders are refused, so that Unity cannot follow them back to the source.
- Every run makes a new folder and never reuses old evidence. Keep `-ArtifactsPath` short: a path over 260
  characters fails on Windows.
- `-TimeoutSeconds` is 7200 by default, 14400 at most.
- A skipped test, a missing file or half a run is a failure, never a pass.

The two scripts for a real level also take a game project; what they do with it is under
[A/B on a real level](#ab-on-a-real-level). The stair script makes its own small project.

The number in the first script's name is history. It compares a feature off and on at one revision.

## The structure tests

`ProbeStructureLifecycleTests` presses the tab's own Calculate over real scene objects: cancel, a change of scene, a
retry, exclusions, the user's ticks, and the route the package ships with (**Rooms from the geometry** on), which
goes through the read of the player's space, the finder's job and both halves of the calculation. The other cases
turn the finder off so that it cannot hide a broken structure default. `ProbeStructureShellTests` checks that the
walls of a structure room become architecture while a crate in `StaticProps`, or in another object named
`StaticModules`, stays furniture.

```powershell
pwsh -NoProfile -File .\Tools~\run-editmode-tests.ps1 `
  -Root (Get-Location).Path `
  -TemplateProject 'D:\Unity\MeshLabTemplate' `
  -UnityPath 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' `
  -Output 'D:\Temp\MeshLab-Structure' `
  -TestFilter 'SashaRX.UnityMeshLab.Tests.ProbeStructureLifecycleTests;SashaRX.UnityMeshLab.Tests.ProbeStructureShellTests' `
  -TimeoutSeconds 1800
```

The tests make their own scenes under `Assets/MeshLabStructureIntegration_*` and remove them. The output holds
`tests.xml` and `unity.log`. The script fails when the filter matches no test.

## The stair matrix

**The script does not complete today.** `Tools~/run-probe-stair-tests.ps1` and the tests went apart when the repair
limit went from 0.5 to 0.25 (pull request 991):

- it demands 43 cases, and `ProbeDiagonalStairTests` has 44;
- it demands a `heavyLeakThreshold` of 0.5 in the metrics, and the tests write 0.25;
- its default baseline is older than the change. The tests check for 0.25 before they save, so run `A` writes none of
  the 39 flight metrics. A baseline from after the change does not have this problem.

So `validation.json` says `completed: false`, whatever the placement does. The metrics of `B` and the results of the
tests are still written and can be read. The rest of this section describes the script as it is meant to work.

A flight of stairs under its own slab, at an angle to the grid, is the hardest small case of a room: a probe over
the slab lights the player under it. `ProbeDiagonalStairTests` (with `ProbeDiagonalStairFixture`) builds such
flights at 25° to 65°, with three step heights, shifted against the grid, with two thicknesses of slab. Each case
samples places the placement never saw: on every tread, in the corners and at the slab's mouth.

Limits, the same for every revision: **0.1** of the light through the slab, **0.5** at one place of a flight, a
probe within **0.9 m** of a corner. The calculation itself repairs a leak from 0.25
(`ProbeOutdoorSettings.HeavyLeak`).

```powershell
pwsh -File .\Tools~\run-probe-stair-tests.ps1 `
  -PackagePath (Get-Location).Path `
  -BaselineRef <commit> `
  -UnityEditor 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' `
  -ArtifactsPath 'C:\UST'
```

`-BaselineRef` must be in the local repository; the script fetches nothing. Its default is the commit before the
stair fix. Three runs:

| Run | Code | Tests |
|---|---|---|
| `A` | the baseline | the two stair files of your checkout laid over it; failed assertions are evidence, not an error |
| `B` | your checkout | the same |
| `B-Probe` | your checkout | everything under `SashaRX.UnityMeshLab.Tests.Probe` |

Read the results in `C:\UST\t-<id>\`:

- `validation.json`: `completed` must be `true`, else `reasons` says why the comparison does not count;
- `comparison.json`: per flight the probes (by kind), rays, the largest leak, places outside, probes in solids,
  seconds, for A and B. The script checks that both used the same sample places and limits.

The script holds its numbers as constants, and a change of the tests has to be made there too, or the comparison never
completes:

- the number of stair cases: `expectedStairCases` and the checks for 43;
- the number of flights that write metrics: `expectedFlightMetrics` and the checks for 39. A case that calls
  `CheckFlight` changes this number as well as the first one.

## A/B on a real level

Both scripts copy a game project, find `Level_Plan.unity` in it (give `-ScenePath` when several files have the name)
and run one test in it,
`ProbeStructureLevelPlanTests.NineDetectedRoomsCompleteTheCalculationWithoutChangingTheScene`. The test presses the
tab's Calculate, waits for the whole run, writes what it measured and checks that the scene did not change. In an
ordinary run of the suite it is ignored.

- The game project is copied and hashed, never opened in Unity, and hashed again at the end. A change of it while
  the script runs fails the run. Nothing is applied, saved or baked in it.
- A local package of the project that depends on further local packages is refused.
- The length of the copied paths is checked before the copy.
- NUnit's own 180 seconds do not apply to the capture test.
- Large copies are removed at the end unless `-KeepInputSnapshot`; the evidence stays.

### Two revisions

What a change of the placement does to the level. Rooms of the structure, named rooms and the open ground are all
calculated.

```powershell
pwsh -File .\Tools~\run-probe-stair-ab.ps1 `
  -PackagePath (Get-Location).Path `
  -BaselineRef <commit> `
  -SourceProject 'C:\Projects\YourGame' `
  -UnityEditor 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' `
  -ArtifactsPath 'C:\UAB' `
  -ExpectedRooms 9
```

The folder `C:\UAB\s-<id>\`:

| File | Holds |
|---|---|
| `validation.json` | `completed` must be `true`; `reasons` |
| `comparison.json` | Totals and per room: probes in A and B and the difference, seconds, places of the player, places outside, covered share, the largest leak |
| `A/`, `B/` | `tests.xml`, `unity.log`, `metrics.json` (every place with its leak), `discovered-rooms.json`, `selected-rooms.json`, `probe-report.txt`, the resolved packages |
| `pa/`, `pb/` | The two packages that ran. Only the capture test itself is shared from your checkout into the baseline |
| `run-info.json`, `candidate-tracked.patch` | What was compared. The patch holds tracked changes only; untracked files are in `pb/` |

How to read it:

- Look at rooms that lost probes and at rooms that gained them. No budget is set for the scene.
- `samePlayerPositions` says whether both revisions measured a room at the same places. When it is `false` the
  largest leaks are of two different samples and may not be compared as better or worse.
- Even the same places are places the calculation itself worked on. For an independent test of a leak use the stair
  matrix.

### The rooms of the structure off and on

Whether the default that takes the rooms of the structure at the first Calculate works on the real level, at one
revision.

```powershell
pwsh -NoProfile -File .\Tools~\run-pr976-structure-ab.ps1 `
  -PackagePath (Get-Location).Path `
  -SourceProject 'C:\Projects\YourGame' `
  -UnityEditor 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' `
  -ArtifactsPath 'D:\Temp\MeshLab-Structure-AB'
```

| Input | `before` | `after` |
|---|---|---|
| The structure default | Already used up, with no area | Fresh: Calculate adds the area itself |
| Rooms from the geometry | Off | Off, so that it cannot hide a broken default |
| Named rooms | Unticked | Unticked |
| Rooms of the structure | Not in the run | In the run; ticked at its end where the player stands in them |
| Open ground | Calculated | Calculated after the rooms |

`ab-<id>/comparison.json` must have `passed: true`. Expected: none of the structure's rooms takes part before, all
of them after. Per room:

- `acceptedOwn` counts the probes the room's own calculation put; `allAcceptedInsideBounds` counts every probe in
  its box, the open ground's too. The second need not be 0 before.
- Before, a room has no places of the player at all. Its coverage is written as `coverageMeasured=false`,
  `outside=-1`, `coveredShare=-1`. Never turn the two columns into a percentage of improvement.
- A room the player stands nowhere in keeps no probe of its own and is named in the notes as left to the open space.
  That is right, not a failure.

### The expected rooms

Both scripts want to know how many rooms the structure finds (`-ExpectedRooms`, 9 by default). The number belongs to
the level and the project's rules as they were in December 2026, not to the package. On another number the test
stops before it calculates and leaves `discovered-rooms.json`: look through it, then run again with the right
number. Give the file back as `-ExpectedInventory` to have the rooms' identities checked as well (object ID, key and
path).

The test also expects five of the rooms by name (`Garage_A1_1`, `GarageBlock_C`, `FairStall`, `Cafe`, `Entrance`).
For another level that list in `ProbeStructureLevelPlanTests` has to be changed.
