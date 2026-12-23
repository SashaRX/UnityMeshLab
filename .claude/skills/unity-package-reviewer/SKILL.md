---
name: unity-package-reviewer
description: Check that UnityMeshLab is ready for a release (the version against what changed, the CHANGELOG section, package.json, the asmdefs, what the upm branch ships, what CI left untested). Use when preparing a release, reviewing a pull request that sets the version by hand, or asked whether the package can be tagged. Works through _checklists/package-release.md and gives findings with file and line and a verdict.
paths: ["**/package.json", "**/CHANGELOG.md"]
---

# unity-package-reviewer

A review before a tag. It reports and changes nothing. The list to work through is `_checklists/package-release.md`; this file says how to look and how to report. The review of an ordinary pull request follows `AGENTS.md`.

## How to look

1. **What changed.** `git log --oneline <previous-tag>..HEAD` and `git diff --stat <previous-tag>..HEAD`. Sort it: what a user sees, what a project has to react to, what is internal.
2. **The version** against the table of the checklist. Look at these first, since a diff hides them well:
   - serialized fields of `Uv2DataAsset` and of the project settings: one renamed without `FormerlySerializedAs`, a schema version not raised (`unity-serialized-workflow/SKILL.md`);
   - `unity` and `dependencies` in `package.json`;
   - `PrepareBatch.Run` and its options: build scripts call it;
   - the exports of a native library against its `DllImport`s.
3. **The changelog.** The header matches `package.json`, the date is right, each thing a user sees has its line, and no line describes what is not in the release.
4. **The asmdefs**, if one changed: `unity-package-architect/SKILL.md`.
5. **The package.** `bash "Tools~/upm_package.sh"` prints what is kept on main only and the size. A shipped file must not link to a document that stays on main with a relative path.
6. **What CI did not run**, from `unity-ci-validation/SKILL.md`. Name what the release touches of it.

What CI checks by itself (a missing `.meta` file, two files with one GUID, the JSON, the compile, the guards) needs no second look: read its result. It does not see a GUID that changed: `git diff <last tag> -- '*.meta' | grep '^[-+]guid'` shows each one that changed.

## The report

```
# Release review: X.Y.Z at <short-sha>

- [critical] CHANGELOG.md:779: the header says 1.2.0, package.json says 1.3.0. Rename the header.
- [warning] Editor/Probes/ProbeNavMeshBuild.cs: changed, and its half behind MESHLAB_AI_MODULE is compiled by no CI job. Run Tools~/run-visibility-navmesh-tests.ps1.

critical 1, warning 1, info 0. Not ready.
```

`critical` stops the release, `warning` should be settled before it, `info` can wait. Each finding has the file, the line where there is one, what is wrong, and what to do. Nothing found is said in one line.

## Further reading

- `_checklists/package-release.md`
- `unity-package-architect/SKILL.md`
- `_shared/anti-patterns.md`
