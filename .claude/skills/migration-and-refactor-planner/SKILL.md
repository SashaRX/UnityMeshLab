---
name: migration-and-refactor-planner
description: Plan a change in UnityMeshLab that reaches across many files or into data already saved in projects (moving files, splitting or merging an assembly, raising the Unity minimum, renaming a serialized field or changing the sidecar's schema, removing a tab or a public member, changing a native export). Use before starting such a change. Gives the order of the steps, what each one breaks, and how to check it without Unity.
---

# migration-and-refactor-planner

The order of the work, for changes that cannot be judged from one file.

## The steps

1. **Find everything first.** `git grep` for the name in `Editor`, `Tests`, `Shaders`, `Tools~`, `Documentation~`, `.github`, `.claude`, `CLAUDE.md` and `AGENTS.md`. A name can also stand in a string: a type name in `-executeMethod`, a path in `Tools~/main_thread_holds.txt`, a fixture in `Tools~/editmode-shard-weights.txt`, a tab in `Tests/Editor/UiMigratedTabsTests.cs`, an asset GUID.
2. **Split it.** One concern per commit, each of which compiles: a move without edits, then the edits. Several small pull requests rather than one large (`CLAUDE.md`).
3. **Check between the steps.** `python3 Tools~/compile_check.py`, and the guards of `unity-ci-validation/SKILL.md`.
4. **Undo by `git revert`** of the one commit. That works only if step 2 was kept.
5. **Say in the pull request** what a project that updates will notice, and put it into `CHANGELOG.md`.

## Moving files

- `git mv` the file and its `.meta` together. The GUID lives in the `.meta`: a script, shader or asset that gets a new one loses its references in every project. For a folder, its own `.meta` moves too.
- A move into another assembly is more than a move: see below.
- The guards list files by path: `Tools~/main_thread_holds.txt` and the `paths` lists of the workflows.

## Splitting or merging an assembly

- Keep the asmdef file that survives, with its `.meta`. Never delete one and make another of the same name.
- Lower assemblies do not name types of higher ones. What they need comes through a hook set on load; what several need moves down to Core. Find the reaches first: they are the real work of a split.
- `internal` types stay reachable only through `InternalsVisibleTo`: one line for each assembly that uses them, and for the tests.
- `versionDefines` do not carry over: a file with `#if MESHLAB_AI_MODULE` that moves into an assembly that does not declare the symbol compiles without its code and without an error.
- `compile_check.py` builds each asmdef under `Editor/` by itself, but not `Editor/Burst`: check its references by hand. `Editor/UnityCli` it builds against a stub of `com.unity.pipeline`.
- Steps for a new one: `unity-package-architect/SKILL.md`.

## Raising the Unity minimum

A project on the old version can no longer install the package, so this needs the owner's word and a major version.

1. `unity` in `package.json`, and the version named in `README.md`, the guide, `repo-conventions/SKILL.md` and `_shared/version-gates.md`.
2. `git grep -n "UNITY_[0-9_]*_OR_NEWER"`: a gate at or below the new minimum goes, with its `#else`. The licence-free compile defines none of these symbols, so it built only the `#else`; what stays may need an entry in `SHIMS` of `Tools~/compile_check.py`.
3. The Unity version of the runners and of their template project (`Tools~/run-editmode-tests.ps1`, `.github/workflows/test.yml`, `Documentation~/Dev/Tests/EDITMODE_CI.md`).

## Data that is already saved

The sidecar `_uv2data.asset` and the project settings outlive every version. Rules and examples are in `unity-serialized-workflow/SKILL.md`. In a plan:

- A renamed field takes `[FormerlySerializedAs]` in the same commit.
- A field of a nested class in a list that is missing from an old file is read as zero, not as its initializer. If zero means something, raise the schema version and set the value on load, as `Uv2DataAsset.OnAfterDeserialize` does.
- A calculation that is replayed from saved settings on import keeps its old way for old entries (`EdgeRelativeWeldSchemaVersion`). Otherwise each model changes on its next import, without anyone asking for it.
- A test reads a file of the old form.

## Removing something

- A tab class is no public API and goes without a period of `[Obsolete]` (`AGENTS.md`). The hub ignores the id that settings keep of it.
- `PrepareBatch.Run` and its options are called by build scripts: keep them, or say in the changelog what replaces them.
- Remove its tests, its lines in the lists above, its pages in the guide and its document in the same pull request.
- The package id, the namespace and the assembly names are not changed any more: asset files, manifests and scripts of projects hold them. The namespace was changed once, from `SashaRX.UnityMeshLab` to `SashaRX.MeshLab`, because the Asset Store takes no "Unity" in one. The assembly names and the keys of saved settings (`SashaRX.UnityMeshLab.WeldMode` and others) kept the old name on purpose.

## A native export

The C++ or Rust signature, its `DllImport` and the struct layouts change in one pull request. The binaries are built after the push, so between the two the managed side meets a library without the new export: it has to fall back, not fail. That is the state of a platform with no binary anyway.

An export whose signature or structs change takes a new name, or a version export asked before the first call (`meshLabRemeshVersion` in `Editor/Remesh/RemeshNative.cs`). Under its old name the old library still answers, reads the arguments wrongly and can take Unity down: nothing falls back.

## Further reading

- `unity-package-architect/SKILL.md`
- `unity-ci-validation/SKILL.md`
- `_shared/version-gates.md`
- `_checklists/package-release.md`
