## Summary
<!-- 1-3 bullet points: what changed and why -->

-

## Changed Zones
<!-- Check all that apply -->

- [ ] `Editor/`: tools, interface
- [ ] `Plugins/` / `Native~/`: native plugins
- [ ] `Shaders/`: compute and render shaders
- [ ] `Tests/`
- [ ] `Tools~/` / `.github/`: checks, scripts, workflows
- [ ] `package.json` / an `.asmdef`: dependencies, assemblies
- [ ] Documents (`README.md`, `CHANGELOG.md`, `Documentation~/`)

## Checklist

- [ ] `python3 Tools~/compile_check.py` and `python3 Tools~/check_main_thread.py` pass
- [ ] `.meta` files present for all new files and folders, GUIDs of moved files kept
- [ ] Undo for all scene modifications; temporary meshes destroyed
- [ ] `#if LIGHTMAP_UV_TOOL_FBX_EXPORTER` around FBX code
- [ ] Interface drawn through `Editor/Ui`
- [ ] A line under `[Unreleased]` in `CHANGELOG.md`, if a user notices the change; `version` in `package.json` untouched (a workflow bumps it)
- [ ] The guide (users) and `Documentation~/Dev` (developers) still say what the code does

## Test Plan
<!-- How to verify this works. What CI does not see (Burst, NavMesh, Direct3D 12, the look of a tab): was it run by hand? -->

-

## Review Notes
<!-- Anything reviewers should know: risks, trade-offs, open questions -->

