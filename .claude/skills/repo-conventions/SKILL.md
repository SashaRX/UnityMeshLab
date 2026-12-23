---
name: repo-conventions
description: Canonical conventions for THIS repository (UnityMeshLab) — the package ID, namespace, Unity version target, CI workflow names, and any deviations from _shared/naming-conventions.md. Use at the start of any non-trivial task in this repo, when creating new C# files (to pick the correct namespace), when adding asmdefs, or when editing package.json. Overrides _shared/* where they conflict.
---

# repo-conventions (UnityMeshLab)

Canonical conventions for the `UnityMeshLab` repository. This file overrides `_shared/naming-conventions.md` where an explicit deviation is documented. Read this first when creating new files, adding asmdefs, or editing `package.json`.

## Identity (canonical target)

| Field | Canonical value |
|---|---|
| Repository | `SashaRX/UnityMeshLab` |
| Display name | `Mesh Lab` |
| Package ID | `com.sasharx.unitymeshlab` |
| Root namespace | `SashaRX.UnityMeshLab` |
| Unity minimum version | `6000.0` (Unity 6) |
| Default branch | `main` |

## Assemblies

| Role | Asmdef name | `rootNamespace` | Platforms |
|---|---|---|---|
| Core (`Editor/Core/`), references nothing of ours | `SashaRX.UnityMeshLab.Core` | `SashaRX.UnityMeshLab` | `Editor` only |
| Light probes (`Editor/Probes/`), references Core | `SashaRX.UnityMeshLab.Probes` | `SashaRX.UnityMeshLab` | `Editor` only |
| Visibility (`Editor/Visibility/`), references Core and Probes | `SashaRX.UnityMeshLab.Visibility` | `SashaRX.UnityMeshLab` | `Editor` only |
| Editor (the rest of `Editor/`), references the three | `SashaRX.UnityMeshLab.Editor` | `SashaRX.UnityMeshLab` | `Editor` only |
| Burst kernels (`Editor/Burst/`), compiled with com.unity.burst | `SashaRX.UnityMeshLab.Burst.Editor` | `SashaRX.UnityMeshLab` | `Editor` only |
| Tests | `SashaRX.UnityMeshLab.Tests.Editor` | `SashaRX.UnityMeshLab.Tests` | `Editor` only |
| Test fixtures (`Tests/Fixtures/`) | `SashaRX.UnityMeshLab.Tests.Fixtures` | `SashaRX.UnityMeshLab.Tests` | see the asmdef |

There is no runtime assembly: the package is an editor tool, and nothing of it is built into a game.

## CI workflows

Located under `.github/workflows/`:

- `build-native.yml` — builds native plugin binaries (platform-specific).
- `meta-check.yml` — *Unity Package Checks*: `.meta` file coverage, `package.json`, the CS0103 identifier heuristic, and the licence-free C# compile of `Editor/` + `Tests/` (`Tools~/compile_check.py`, .NET SDK against the NuGet Unity reference assemblies, both FBX define variants).
- `sonar-static-analysis.yml` — *SonarQube*: the compile-check build analysed with `dotnet-sonarscanner` on the self-hosted server (Community edition): `main` into the project itself with the quality gate enforced, a PR into a per-run throwaway project whose issues `Tools~/sonar-pr-check.mjs` filters to the PR's changed lines (any new finding reds the check, except the advisory rules S3776/S3267/S3358/S1075, reported only; S125/S1104/S107/S1168 are off in the begin step with their reasons). `sonar-backlog-report.yml` is the manual read-only triage report; `Tools~/sonar-mcp.sh` the read-only MCP server. Needs the `SONAR_TOKEN` secret; skips with a notice without it. Runbook: `docs/sonar-autofix.md` of SashaRX/Space (the tools are in `Tools~/`, their config in `~/.config/meshlab/`). `sonar-autofix.yml` fixes findings of a pull request with a model and pushes them to its branch.
- `version-bump.yml` — automates `package.json` version bumps.
- `test.yml` — *Unity Tests*: every EditMode test on self-hosted runners with an activated Unity, split into shards (`Tools~/editmode_shards.py`); about 20 minutes. How it is set up: `Documentation~/editmode-ci.md`. Fixtures behind `MESHLAB_AI_MODULE` are not in it: `Tools~/run-visibility-navmesh-tests.ps1` runs them.
- `upm-branch.yml` — *UPM Branch*: publishes the `upm` branch, the package alone as a project installs it (`Tools~/upm_package.sh`: `Editor/`, `Plugins/`, `Shaders/`, `package.json`, README, CHANGELOG, LICENSE; no `Documentation~/`, `Tools~/`, `Native~/`, `Tests/`), from main after the version bump, and `upm/v*` for each `v*` tag. Commits are appended, never rewritten (lock files hold them). On a PR it fails when a new top-level entry is in neither of the script's lists.
- `release.yml` — tag-triggered GitHub Release; verifies `v<version>` tag matches `package.json` and extracts the matching section from `CHANGELOG.md`.

## Deviations from `_shared/naming-conventions.md`

Every assembly under `Editor/` has the root namespace `SashaRX.UnityMeshLab`, without `.Editor`. Historical namespace and package-ID deviations were resolved in the 1.0.0 release.

## Primary domain vocabulary

Terms that identify tasks as in-scope for this repo (used as description triggers elsewhere):

- Mesh editor, mesh hygiene, mesh repacking.
- Lightmap UV, UV2, baked lightmap, UV transfer.
- LOD group, LOD UV workflow, LOD sibling detection.
- FBX export (gated by `LIGHTMAP_UV_TOOL_FBX_EXPORTER`).
- Sidecar asset (`Uv2DataAsset` — persists UV2/collision data next to FBX).

## Repo-specific rules (from CLAUDE.md)

Shared with agents via `CLAUDE.md`:

- Log via `UvtLog.Info` / `UvtLog.Warn` / `UvtLog.Error` — prefixed `[MeshLab]`.
- Use `Undo.RecordObject` / `Undo.AddComponent` / `Undo.DestroyObjectImmediate` for scene modifications.
- Call `RestoreWorkingMeshes()` before clearing/switching LODGroup context.
- Destroy temporary meshes (repacked, transferred, welded) when no longer needed.

## Migration history

- **1.0.0 (2026-04-20)** — package ID, namespace, and repository URL were standardized to the current UnityMeshLab identity. Downstream migration steps are recorded in `CHANGELOG.md`.

## Further reading

- `_shared/naming-conventions.md`
- `_shared/version-gates.md`
- `migration-and-refactor-planner/SKILL.md`
- `unity-package-architect/SKILL.md`
- `unity-ci-validation/SKILL.md`
