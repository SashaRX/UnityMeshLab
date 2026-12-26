---
name: repo-conventions
description: Conventions of THIS repository (UnityMeshLab), with the package ID, namespace, Unity version, the assemblies and which may reference which, what each CI workflow does, how versions and releases are made, where documents go. Use at the start of any non-trivial task in this repo, when creating C# files (to pick the namespace and the assembly), when adding asmdefs, or when editing package.json or CHANGELOG.md. Overrides _shared/* where they conflict.
---

# repo-conventions (UnityMeshLab)

The identity and the fixed facts of this repository. The rules for writing code are in `CLAUDE.md` and `AGENTS.md`; this file does not repeat them. Where it differs from `_shared/`, this file wins.

## Identity

| Field | Value |
|---|---|
| Repository | `SashaRX/UnityMeshLab` |
| Display name | `Mesh Lab` |
| Package ID | `com.sasharx.unitymeshlab` |
| Namespace | `SashaRX.MeshLab` (tests: `SashaRX.MeshLab.Tests`) |
| Unity minimum version | `6000.0` (Unity 6), `unityRelease` `0f1`; CI runs `6000.2.6f2` |
| Default branch | `main` |

The package ID and the asmdef names have been final since 1.0.0: projects and sidecar assets refer to them. The namespace was `SashaRX.UnityMeshLab` until the Asset Store asked for one without "Unity"; it is final too, and `Tools~/store_package.py` stops at a namespace with that word.

## Assemblies

| Folder | Asmdef | References | Platforms |
|---|---|---|---|
| `Editor/Core/` | `SashaRX.UnityMeshLab.Core` | nothing of ours | `Editor` |
| `Editor/Probes/` | `SashaRX.UnityMeshLab.Probes` | Core | `Editor` |
| `Editor/Visibility/` | `SashaRX.UnityMeshLab.Visibility` | Core, Probes | `Editor` |
| the rest of `Editor/` | `SashaRX.UnityMeshLab.Editor` | Core, Probes, Visibility, the FBX Exporter | `Editor` |
| `Editor/Burst/` | `SashaRX.UnityMeshLab.Burst.Editor` | the four above, Burst, Collections; compiled only with com.unity.burst 1.8 and com.unity.collections 2.1 or newer | `Editor` |
| `Editor/UnityCli/` | `SashaRX.UnityMeshLab.UnityCli.Editor` | Editor, Core, Unity's Pipeline; compiled only with com.unity.pipeline 1.0.0 or newer | `Editor` |
| `Tests/Editor/` | `SashaRX.UnityMeshLab.Tests.Editor` | Core, Probes, Visibility, Editor, Tests.Fixtures, Autodesk.Fbx | `Editor` |
| `Tests/Fixtures/` | `SashaRX.UnityMeshLab.Tests.Fixtures` | nothing of ours; components that tests put on scene objects | all, with `UNITY_INCLUDE_TESTS` |

There is no runtime assembly: the package is an editor tool, and no C# of it goes into a game. The import settings of the native libraries (`xatlas-unity`, `meshlab-rays`, `meshlab_foil`) keep them out of player builds too.

The root namespace of every assembly under `Editor/` is `SashaRX.MeshLab`, without `.Editor`. A file in Core, Probes or Visibility never names a type of the main editor assembly; what it needs from there comes through a hook set on load.

## CI workflows

In `.github/workflows/`:

- `meta-check.yml`, *Unity Package Checks*: `.meta` files, `package.json`, undeclared identifiers (`Tools~/check_undeclared_identifiers.py`), tool and library boundaries (`Tools~/check_tool_dependencies.py`), nothing new on the main thread (`Tools~/check_main_thread.py`), the guide against the interface and its two languages against each other (`Tools~/check_guide.py`), the C# compile without a licence (`Tools~/compile_check.py`), the tests of the Python and Node tools.
- `test.yml`, *Unity Tests*: every EditMode test on self-hosted runners with an activated Unity, in four shards (`Tools~/editmode_shards.py`). How it is set up: `Documentation~/Dev/Tests/EDITMODE_CI.md`.
- `sonar-static-analysis.yml`, *SonarQube*: `main` into the project on the self-hosted server with its quality gate, a pull request into a throwaway project. Any new finding on a line the pull request changes reds the check, except for the advisory rules (`ADVISORY_RULES` in `Tools~/sonar-pr-check.mjs`), which the analysis of `main` leaves out altogether. Rules that are off are listed with their reasons in the workflow's Analyse step. Without the `SONAR_TOKEN` secret the scan is skipped with a notice.
- `sonar-autofix.yml`: fixes the findings of a pull request with a model and pushes them to its branch; called by the scan, or by hand with a pull request number.
- `sonar-backlog-report.yml`: a read-only report of the open findings, started by hand. `Tools~/sonar-mcp.sh` is the read-only MCP server for the same data.
- `build-native.yml`: builds and tests `Native~/` on Windows, Linux and macOS; on a push it commits the binaries to `Plugins/`.
- `version-bump.yml`: bumps the patch version on a push to `main` that touches `Editor/`, `Plugins/`, `Native~/` or `Shaders/` and did not change the version itself.
- `upm-branch.yml`, *UPM Branch*: publishes the package alone as the branch `upm`, and `upm/v*` for each `v*` tag (`Tools~/upm_package.sh`). On a pull request it fails when a new top-level entry of the repository is in neither of the script's lists.
- `release.yml`: on a `v*` tag, checks the tag against `package.json` and makes the GitHub release from the matching section of `CHANGELOG.md`.

The Sonar runbook is `docs/sonar-autofix.md` of SashaRX/Space; here the tools are in `Tools~/` and their config is in `~/.config/meshlab/`.

## Versions and changelog

- A pull request does not touch `version`: the workflow bumps the patch after the merge.
- A change a user notices gets a line under `## [Unreleased]` in `CHANGELOG.md`.
- A release sets its version by hand: `_checklists/package-release.md`.
- A public member marked `[Obsolete]` stays until 2.0, where all of them go at once: none is removed in a 1.x version.

## Where documents go

- `Documentation~/Guide/`: the user's guide, the same pages in `en/` and `ru/`. It ships with the package, and the window shows it beside the tabs. A label changed in code is changed there in the same pull request.
- `README.md` and `README.ru.md`: what the package is, how to install it, the tabs. They say the same.
- `Documentation~/Dev/`: notes for people who change the code, indexed in its `README.md`.
- `Documentation~/Dev/EXPERIMENTS.md`: the log of experiments. Read it before changing the transfer pipeline, add to it after one.

## Further reading

- `CLAUDE.md` (code rules, the map of `Editor/`), `AGENTS.md` (zones, hard rules, what a review looks for)
- `_shared/naming-conventions.md`
- `unity-package-architect/SKILL.md`, `unity-ci-validation/SKILL.md`
