# AI Agent Rules: UnityMeshLab

Shared rules for all AI agents (Codex, Claude, etc.) working on this repository.

Start here, then read `CLAUDE.md` for the code rules and the map of `Editor/`, and the skill for the kind of change in `.claude/skills/`.

## Entry points

- **Identity, assemblies, CI workflows, versions, where documents go**: `.claude/skills/repo-conventions/SKILL.md`.
- **Naming, version gates, anti-patterns**: `.claude/skills/_shared/`.
- **Checklists** (undo, prefab, batch, release): `.claude/skills/_checklists/`.
- **How the parts work and why**: `Documentation~/Dev/README.md`, the index of the developer notes. The interface: `Documentation~/Dev/UI_GUIDELINES.md`.

## Package-specific zones

| Zone | Purpose | Sensitivity |
|------|---------|-------------|
| `Editor/` | All the code: the main assembly and Core, Probes, Visibility, Burst, UnityCli beside it | High: assembly boundaries, Undo, lifecycle, the main thread |
| `Plugins/` | Native binaries: `xatlas-unity` (xatlas, meshoptimizer, V-HACD, CoACD), `meshlab-rays` (rays, our own), `meshlab_foil` | Critical: must match the `Native~/` source |
| `Native~/` | Source of the native plugins: C++, and Rust in `foil/` | Critical: a push rebuilds the binaries and commits them to the branch |
| `Shaders/` | Compute and render shaders | Medium: CI runs Direct3D 11 only |
| `Tests/` | EditMode tests and their fixtures | Medium: four shards on self-hosted runners |
| `Tools~/` | Checks that CI runs, the package script, benches | Medium: a check that stops seeing its fault stays green |
| `package.json` | UPM manifest | High: the version is bumped by a workflow |

## Domain-specific hard rules (not covered by skills)

- **Native plugins**: never commit a `Plugins/*.dll`, `*.so` or `*.dylib` by hand; `build-native.yml` builds them from `Native~/`.
- **Transfer pipeline experiments**: read `Documentation~/Dev/EXPERIMENTS.md` before modifying `GroupedShellTransfer`, `XatlasRepack`, or `SymmetrySplitShells`. One experiment per PR, documented in `Documentation~/Dev/EXPERIMENTS.md`.
- **LODGroup lifecycle**: call `RestoreWorkingMeshes()` before clearing or switching LODGroup context.
- **LOD / collision naming**: `Name_LOD{N}` (e.g., `Chair_LOD0`), `Name_COL` or `Name_COL_Hull{N}`. `MeshNaming` is the only reader of names; the group key is `MeshNaming.GroupKey()`.
- **Sidecar assets**: `ModelName_uv2data.asset` keeps UV2 and collision data beside the FBX. One written by an older version has to load.
- **The main thread**: nothing holds it. Long work is a `UiJob`; `Tools~/check_main_thread.py` refuses a new blocking call, and `Tools~/main_thread_holds.txt` only shrinks.
- **Interface**: drawn through `Editor/Ui/` and `UiTheme`, by the rules of `Documentation~/Dev/UI_GUIDELINES.md`.
- **FBX exporter**: code gated by `#if LIGHTMAP_UV_TOOL_FBX_EXPORTER`.
- **Logging**: `UvtLog.Info` / `UvtLog.Warn` / `UvtLog.Error` (prefix `[MeshLab]`).
- **Sonar findings** (self-hosted SonarQube; the runbook is `docs/sonar-autofix.md` of SashaRX/Space, the tools are in `Tools~/`, their config in `~/.config/meshlab/`): fixed or left alone, never suppressed: no `NOSONAR`, `#pragma warning disable`, `SuppressMessage`, exclusions or issue status changes to get green. The rule policy itself (rules off, rules advisory) lives in the scanner's begin step of `.github/workflows/sonar-static-analysis.yml` and `ADVISORY_RULES` in `Tools~/sonar-pr-check.mjs`, decided per rule with a written reason.

Mutation safety, package structure, serialization, CI and releases are in the skills, not here.

## Review focus

What a review of this package has to catch. CI already checks `.meta` files, the compile, the tests, the assembly boundaries and blocking calls.

1. **API breaks**: public method signatures, removed types, renamed serialized fields, a `.meta` with a new GUID.
   A tab class (an `IUvTool` under `Editor/Tools/`) is not public API: it may be removed or made `internal` in any version, without an `[Obsolete]` period; what settings keep of it is its `[MeshLabTool]` id, which the hub ignores once the tab is gone.
2. **Assembly boundaries**: Core, Probes and Visibility name no type of the main editor assembly; what they need comes through a hook set on load. A symbol used in `#if` is in the `versionDefines` of that file's own asmdef, or the code is silently left out.
3. **Serialization**: a changed name or type of a `[Serializable]` field breaks existing sidecar assets and project settings.
4. **Domain reload**: statics start empty after it, while hidden objects, temporary meshes and native memory made before it are still there and need their cleanup. An import worker has statics of its own.
5. **Native plugin ABI**: C# marshalling matches the C++ and Rust signatures exactly, and a missing or older library is survived.
6. **LODGroup lifecycle**: `RestoreWorkingMeshes()` before the context changes, `ForceLOD(-1)` before the reference to the LODGroup is dropped.
7. **Mesh lifecycle**: temporary meshes destroyed, `MeshFilter.sharedMesh` restored, also after a cancel or an exception.
8. **Undo coverage**: scene modifications can be undone (`unity-undo-prefab-safety`).
9. **Drawing**: no scene, selection or asset scan, no `GetComponentsInChildren` and no allocation per frame in `OnGUI` or the Scene view's callback.
10. **A user's file**: written whole or not at all (`WholeFile`, `Editor/Assets/FbxExport.cs`).

A finding has a severity (P0 stops the merge, P1 should be fixed, P2 is nice to have), the file and line, the problem in one sentence and a concrete fix. Skip praise and the obvious.

A release is reviewed with `unity-package-reviewer`; what goes stale in the repository, with `repo-auditor`.
