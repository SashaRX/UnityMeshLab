---
name: unity-ci-validation
description: Read, reproduce and change the CI of UnityMeshLab (a red check of a pull request, the EditMode shards on the self-hosted Unity runners, the licence-free compile, the source guards, the Sonar scan, native builds, and running Unity in batch mode by hand). Use when creating or editing .github/workflows/*.yml, diagnosing a failed CI run, adding a test or a check, or writing an -executeMethod entry point. Knows which code no CI job compiles and why -quit never goes with -runTests.
paths: [".github/workflows/**/*.yml", ".github/workflows/**/*.yaml", "**/Tools~/**"]
---

# unity-ci-validation

What each workflow is for is listed in `repo-conventions/SKILL.md`. This file says how to reproduce a check, what CI does not see, and how to change it.

## Reproduce a red check

| Check | By hand |
|---|---|
| Compile C# against Unity reference assemblies | `python3 Tools~/compile_check.py` (.NET SDK 8 and NuGet; no Unity) |
| Guard against undeclared identifiers | `python3 Tools~/check_undeclared_identifiers.py Editor Tests` |
| tool and library boundaries | `python3 Tools~/check_tool_dependencies.py` |
| nothing new holds the main thread | `python3 Tools~/check_main_thread.py` |
| Validate .meta files | the loop in `meta-check.yml`; every file in `Editor/`, `Plugins/`, `Shaders/`, `Tests/` and at the root has one |
| Package contents | `bash "Tools~/upm_package.sh"`; a new top-level entry goes into its `SHIP` or `KEEP` list |
| EditMode tests | `Tools~/run-editmode-tests.ps1` with `-TestFilter`, on Windows with an activated Unity |
| SonarQube | the findings are in the job summary and in the artifact `sonar-pr-findings-<N>`; fix them or leave them, never suppress them (`AGENTS.md`) |
| Native libraries | `ctest` after a CMake build with `-DMESHLAB_BUILD_TESTS=ON`; `cargo test --release --locked` in `Native~/foil` |

The first five need no Unity and answer in minutes. Run them before a push.

## EditMode tests

Self-hosted runners, because Unity no longer activates a Personal licence by hand, so a hosted runner cannot start the editor. `Documentation~/Dev/Tests/EDITMODE_CI.md` describes the shards, the weights, the memory hook and a run on one machine. In short:

- Four shards, one Unity process each. The last shard takes every fixture that the weights file does not name, so a new fixture runs without being registered anywhere.
- `result` checks that the shards together ran each test exactly once. A shard that is green by itself is not enough.
- The runners' test project has no com.unity.modules.ai and no Burst.
- Forks get no Unity run: their code never runs on the licensed host.

```powershell
pwsh -File .\Tools~\run-editmode-tests.ps1 -Root . -TemplateProject <template> `
    -UnityPath 'C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe' `
    -Output D:\Temp\EditMode -TestFilter SashaRX.UnityMeshLab.Tests.MeshNamingTests
```

The script copies the package into a project of its own; the checkout and the template stay as they are.

## What CI does not see

- Code behind `MESHLAB_AI_MODULE`, `MESHLAB_BURST` and `MESHLAB_COLLECTIONS`: compiled by no job. `Tools~/run-visibility-navmesh-tests.ps1` covers the NavMesh half by hand.
- Direct3D 12, Vulkan and Metal: the runners use Direct3D 11. For a change to a shader see `Documentation~/Dev/Tests/GRAPHICS_API.md`.
- A test that skips itself for want of a graphics device, a module or a file is reported as skipped, not as failed.
- The look of the interface, and how long anything takes.

Say in the pull request what of this the change touches, and whether it was run by hand.

## Unity in batch mode

```
Unity.exe -batchmode -force-d3d11 -projectPath <project> -runTests -testPlatform EditMode
          -testFilter <filter> -testResults <tests.xml> -logFile <unity.log>
```

- No `-quit` with `-runTests`: the test runner ends the editor itself, and `-quit` can end it before the results are written. The same goes for an `-executeMethod` that works on from the editor update.
- No `-nographics` for the package's tests: those that render need a device.
- `-force-d3d11`: under Direct3D 12 the editor can crash on exit after every test has passed.
- Exit code 0 is a pass, 2 means that some cases did not pass, `[Ignore]`d ones included; the script lets a run through whose only cases of that kind are ignored. Any other code is a crash or a compile error, even beside a complete `tests.xml`: read the end of the log, and look for `error CS`.

An `-executeMethod` entry point is `public static` with no arguments and reads its options from the command line. It ends with `EditorApplication.Exit(code)`, only when `Application.isBatchMode`. `SmokeRun.RunBatch` and `PrepareBatch.Run` are examples. Nothing it reaches may open a dialog in batch mode: `EditorUtility.DisplayDialog` has nobody to answer it there, so such code asks `Application.isBatchMode` first and takes its default.

## Changing a workflow

- Pin an action to a commit, with the version in a comment. Older workflows still name `@v4`; do not copy that. `permissions` starts at `contents: read` or empty, and one job asks for more. `actions/checkout` gets `persist-credentials: false`.
- A secret reaches a script through `env`, never by `${{ }}` inside `run`. The same goes for anything a pull request's author can write: a branch name, a title.
- A push made with `GITHUB_TOKEN` starts no workflow. That is why `upm-branch.yml` also waits for the end of the bump and of the native build through `workflow_run`.
- `meta-check.yml`, `version-bump.yml` and the Sonar scan run only for the paths they list. A new kind of file needs its path there.
- A script a workflow depends on has a self-test that needs no secret and no Unity, and the workflow runs it first.
- No check that is always green: a job that cannot run says so in a notice, and one that must run fails.

## Further reading

- `Documentation~/Dev/Tests/EDITMODE_CI.md`, `Documentation~/Dev/Tests/SONAR.md`
- `_shared/version-gates.md`
- `_checklists/package-release.md`
