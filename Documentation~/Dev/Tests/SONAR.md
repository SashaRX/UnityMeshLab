# SonarQube: what is scanned, what blocks, and coverage

A self-hosted SonarQube Community Build scans the C# of the package. It has no branches and no pull request view, and a
scan replaces the whole project. Everything below follows from that.

| File | What it does |
|---|---|
| `.github/workflows/sonar-static-analysis.yml` | The workflow *SonarQube*: a scan per pull request, and of main after a push. Its header explains the reasons |
| `Tools~/sonar-pr-check.mjs` | Reads the issues, keeps those on changed lines, deletes the throwaway project |
| `Tools~/run-unity-coverage.ps1` | Runs EditMode tests with Code Coverage for main |
| `Tools~/sonar-unity-coverage.py` | Turns that coverage into Sonar's format |
| `.github/workflows/sonar-backlog-report.yml` | By hand: every open issue of main, read only |
| `.github/workflows/sonar-autofix.yml` | Fixes new findings of a pull request with subscription CLIs on the self-hosted runner |

## What blocks

- **Main** has to pass the server's Quality Gate. Coverage of new code counts there.
- **A pull request** is scanned into a project of its own that is deleted afterwards. A finding on a line it adds or
  changes fails the check, except for the advisory rules.
- **Advisory rules** are reported and do not block a pull request: S3776 (cognitive complexity), S3267 (use LINQ),
  S3358 (nested ternary), S1075 (path delimiter), S4036 (command without an absolute path), S1133 (deprecated code to
  remove). The reasons stand at the top of `sonar-pr-check.mjs`. The analysis of main leaves these rules out (the
  second list in the scanner's begin step, kept equal to `ADVISORY_RULES` by a test), so main's gate does not fail on
  a finding that no pull request was asked to fix, and main's project on the server does not show them. A pull
  request's check is where they are seen.
- **Rules switched off** for the whole package are in the scanner's begin step of the workflow, each with its reason:
  S125, S1104, S107, S1168, and S1215 in `Editor/Bench` only.

Do not turn a check green by a lower threshold, an exclusion, a suppressed rule or an issue marked as accepted. Fix the
code, or change the lists above in a pull request that says why.

Two refactorings that Sonar suggests are wrong here. Keep `/` when a path is an asset path: `Path.Combine` gives
backslashes on Windows. Keep an explicit loop where every item must be tried: LINQ's `Any` or `All` stops after the
first failed export and skips the rest.

## Coverage of main

1. The plan job fixes the commit. A run from another branch refuses to scan as main.
2. The self-hosted runner (`vars.CI_RUNNER`, a WSL host) starts PowerShell 7 on Windows with
   `run-unity-coverage.ps1`. This job runs only code of main.
3. The script copies the package and a template project into a new folder under `D:/Temp/UnityMeshLab-Coverage`, runs
   the suites it lists and deletes the folder. It fails when a test failed, when a suite of `$requiredSuites` has no
   passed case, or when one of the regression cases it names did not pass. Six suites stand only in the filter
   (`$testFilter`) and are not checked this way: `LodChainTests`, `LodCoreGenerateTests`, `LodMeasureTests`,
   `LodGenerationToolTests`, `CollisionElementTests` and `CollisionMeshToolTests`. If one of them is renamed, the
   script still passes.
4. The artifact `unity-main-coverage` holds the raw OpenCover reports, `tests.xml`, `unity.log` and a SHA-256 of every
   C# file of `Editor`, `Tests` and `Runtime`.
5. `sonar-unity-coverage.py` refuses a run with a failed test and a run whose hashes differ from the scanned checkout.
   A missing or stale measurement fails the scan. It is never replaced by an estimate.

Four assemblies are measured: Editor, Core, Probes and Visibility (`-coverageOptions assemblyFilters` in the script).
Code in `Editor/Burst` (`SashaRX.UnityMeshLab.Burst.Editor`) gets no coverage from this run, whatever tests it has.

**A new suite does not count until it is added to the script's lists.** This is separate from the Unity Tests workflow,
which runs everything without coverage.

Of Light Probes four suites are measured (`$probeSuites`): `ProbeOutdoorTests`, `ProbeDraftTests`,
`ProbeAreaUiRegressionTests` and `ProbeRoomStructureTests`, the lightest ones. With sixteen suites the run did not end
within its time limit (35 minutes in the script, 40 for the job), and a run that times out leaves main with no analysis
at all. Code that only the other Light Probes suites reach counts as not covered. Before adding a suite, compare the
duration of the job `Unity coverage for main` with and without it.

| Repository variable | What it holds |
|---|---|
| `UNITY_COVERAGE_EDITOR_PATH` | Windows path of an activated Unity |
| `UNITY_COVERAGE_TEMPLATE_PROJECT` | A project with `Assets`, `Packages` and `ProjectSettings` that lists the package in `testables` |
| `UNITY_COVERAGE_POWERSHELL` | PowerShell 7 as WSL reaches it; `pwsh.exe` when not set |

By hand, on Windows and then anywhere:

```powershell
pwsh -File Tools~\run-unity-coverage.ps1 -Root . -TemplateProject <project> -UnityPath <Unity.exe> -Output <new folder>
```

```sh
python3 Tools~/sonar-unity-coverage.py --root . --bundle <that folder> --output <that folder>/coverage.xml
```

## When main fails

The job `main` of the run ends with the gate's verdict per condition, in its summary and in its log (the step
*Summarize the main analysis*): which condition failed, its threshold and the value.

1. Run *Sonar Backlog Report* by hand. Its artifact has `*.quality-gate.json`, `*.new-issues.json` and
   `*.new-coverage.json` beside the full backlog, so new code is told from old.
2. For coverage look into `unity-main-coverage` first: did the tests pass, did the hashes match.
3. The number on the server decides. A local estimate from the Git diff differs from Sonar's period of new code.

Both tokens are passed to the tool on purpose. `SONAR_API_TOKEN` is tried first, then `SONAR_TOKEN`; an expired one must
not hide a valid one.
