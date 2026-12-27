---
name: unity-package-architect
description: Change the shape of the UnityMeshLab package (package.json, an asmdef with a new assembly, reference or versionDefine, a new top-level file or folder, Native~ and Plugins, what the upm branch ships) or lay out a new SashaRX package. Use when editing package.json or an .asmdef, adding or splitting an assembly, adding a folder at the repository root, or when a type cannot be reached across assemblies.
paths: ["**/package.json", "**/*.asmdef", "**/*.asmref"]
---

# unity-package-architect

The names, the assemblies and what each may reference are in `repo-conventions/SKILL.md`. This file says how to change them. A release is `_checklists/package-release.md`; a move across many files is `migration-and-refactor-planner`.

## The tree

| Folder | What | Imported by Unity |
|---|---|---|
| `Editor/` | all code, in six assemblies | yes |
| `Shaders/`, `Plugins/` | shaders and compute; the native binaries | yes |
| `Tests/` | EditMode tests and fixtures, kept on main and out of `upm` | yes |
| `Documentation~/`, `Tools~/`, `Native~/` | documents, scripts, C++ and Rust sources | no: a name ending in `~` is skipped and takes no `.meta` |

There is no `Runtime/`: the package does nothing in a player, and every assembly has `includePlatforms: ["Editor"]`, but for `Tests/Fixtures/` (components that tests put on scene objects: all platforms, with `UNITY_INCLUDE_TESTS`). Do not add one for form's sake.

Everything else that is committed has its `.meta`, files at the root and folders included. A new one gets a new GUID, never a copy of another file's.

A new entry at the root is named in `Tools~/upm_package.sh`: `SHIP` if a project that installed the package needs it, `KEEP` if it stays on main. The check "Package contents" fails until it is.

## package.json

- `version`: three numbers, no suffix. `version-bump.yml` raises the patch after a merge, so a normal pull request leaves it alone.
- `unity`: `6000.0`, the minimum, with `unityRelease` `0f1`: every 6000.0. The Asset Store asks for both. Raising either is a migration.
- `dependencies`: `com.unity.formats.fbx` alone, at an exact version (Unity takes the highest that any package asks for; a range is not valid). A package that is only useful when present is no dependency: it goes into `versionDefines`.
- There is no `samples` array and no `Samples~/`. If one comes, each entry's `path` is a folder under `Samples~/`, and `Samples~` goes into `SHIP`.

## An asmdef

- The file name equals `name`. `rootNamespace` is `SashaRX.MeshLab` (tests: `.Tests`), the same for each assembly: the assemblies split what is compiled together, not the namespace.
- `includePlatforms` and `excludePlatforms` are never both filled.
- `versionDefines` defines a symbol when a package is there; `defineConstraints` drops the whole assembly when a symbol is missing. A symbol is known only inside the assembly that declares it: `MESHLAB_AI_MODULE` is declared in the Probes, the Editor and the tests' asmdef, `LIGHTMAP_UV_TOOL_FBX_EXPORTER` in the last two. See `_shared/version-gates.md`.
- A reference to an assembly of a package that may be absent belongs in an assembly of its own behind `defineConstraints`, as `Editor/Burst` and `Editor/UnityCli` do. Unity ignores a missing reference, and the code that needs it then does not compile.
- `allowUnsafeCode` only where there is unsafe code (Editor, Burst).

## A new assembly under `Editor/`

Worth it when its code needs nothing of the main assembly: it then compiles by itself and an edit elsewhere leaves it alone.

1. The asmdef with its references, lower assemblies only. A cycle is an error in Unity.
2. An `<Name>AssemblyInfo.cs` with `InternalsVisibleTo` for each assembly that uses it and for `SashaRX.UnityMeshLab.Tests.Editor`.
3. The new assembly in the references of the main, the Burst and the tests' asmdef, where they use it.
4. What the code needs from the main assembly comes through a hook that the main assembly sets on load. `ProbeSceneRules.ProjectSource`, set by `MeshLabProjectSettings`, is the example.
5. `python3 Tools~/compile_check.py`: it builds each asmdef under `Editor/` as its own project, so a reach across a boundary fails there as in Unity.
6. The assemblies table in `repo-conventions/SKILL.md`, and `CLAUDE.md`.

## Native code

Sources in `Native~/`, binaries in `Plugins/`, each with a `.meta` that limits it to the editor on its platform. After a push that touches `Native~/`, on any branch, `build-native.yml` builds the binaries and commits them to that branch: do not commit one built by hand, and pull before the next push. A changed export needs the change on both sides, and the managed side has to live with a missing or an older library: a platform may have none.

## A new package

`unity-package-bootstrap` copies `_template/package-template/`: `Runtime/` with `SashaRX.<Package>.asmdef`, `Editor/` with `SashaRX.<Package>.Editor.asmdef` that references it, `Tests/Editor/` with `UNITY_INCLUDE_TESTS`, `Samples~/Basic/`, `Documentation~/index.md`, and `package.json`, `README.md`, `CHANGELOG.md`, `LICENSE` at the root. Runtime code never references the Editor assembly. A package that is a tool of the editor only, as this one, drops `Runtime/`.

## Further reading

- `repo-conventions/SKILL.md`
- `_shared/version-gates.md`
- `_checklists/package-release.md`
